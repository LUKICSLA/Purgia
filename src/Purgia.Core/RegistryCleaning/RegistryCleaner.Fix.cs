using System.Security;
using System.Text;
using Microsoft.Win32;
using Purgia.Core.Util;

namespace Purgia.Core.RegistryCleaning;

public static partial class RegistryCleaner
{
    // ================================================================== Fix with backup

    /// <summary>Fixes problems; keys that could not be backed up are skipped. Cancelled while it backs up it throws, nothing was changed then;
    /// later it returns what was done until then</summary>
    public static RegFixResult Fix(IReadOnlyList<RegIssue> issues, Action<string>? progress, CancellationToken ct)
    {
        var result = new RegFixResult();
        if (!OperatingSystem.IsWindows() || issues.Count == 0) return result;

        var categories = Categories().ToDictionary(c => c.Id);
        var allowedRoots = categories.Values.ToDictionary(c => c.Id, c => c.Roots);

        // 1) backup
        Directory.CreateDirectory(BackupDirectory);
        var tmpDir = Path.Combine(Path.GetTempPath(), "purgia_reg_" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(tmpDir);
        var exports = new List<string>();
        var backedUp = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            int i = 0;
            foreach (var key in issues.Select(x => x.FullKey).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                ct.ThrowIfCancellationRequested();
                progress?.Invoke($"Backing up {key}");
                var file = Path.Combine(tmpDir, $"{i++}.reg");
                var (code, output) = RunReg($"export \"{key}\" \"{file}\" /y /reg:64");
                if (code == 0 && File.Exists(file))
                {
                    exports.Add(File.ReadAllText(file)); // reg.exe exports in UTF-16 with a BOM
                    backedUp.Add(key);
                }
                else result.Errors.Add($"Backup failed ({key}): {output.Trim()}");
            }

            if (exports.Count > 0)
            {
                result.BackupFile = NewBackupFile("purgia_registry");
                File.WriteAllText(result.BackupFile, MergeRegExports(exports), Encoding.Unicode);
                Log.Write($"REGBACKUP {result.BackupFile}");
            }
        }
        finally
        {
            try { Directory.Delete(tmpDir, true); } catch { }
        }

        // 2) fix, but only what is still broken: a program may have been installed again since the check
        var broken = new Dictionary<string, HashSet<string>>();
        static string Id(RegIssue i) => $"{i.Kind}|{i.FullKey}|{i.ValueName}".ToUpperInvariant();
        foreach (var issue in issues)
        {
            if (ct.IsCancellationRequested) { result.Cancelled = true; break; }
            if (categories.TryGetValue(issue.CategoryId, out var category))
            {
                if (!broken.TryGetValue(issue.CategoryId, out var now))
                    broken[issue.CategoryId] = now = category.Scan(CancellationToken.None).Select(Id).ToHashSet();
                if (!now.Contains(Id(issue)))
                {
                    result.AlreadyFine++;
                    result.Gone.Add(issue);
                    continue;
                }
            }
            if (!backedUp.Contains(issue.FullKey)) { result.SkippedNoBackup++; continue; }
            if (!IsAllowed(issue, allowedRoots))
            {
                result.Failed++;
                result.Errors.Add($"Outside the allowed area, skipped: {issue.FullKey}");
                continue;
            }

            progress?.Invoke($"Fixing {issue.FullKey}");
            try
            {
                ApplyFix(issue);
                result.Fixed++;
                result.Gone.Add(issue);
                Log.Write($"REG  {issue.Kind} {issue.FullKey}{(issue.ValueName is null ? "" : " :: " + issue.ValueName)}");
            }
            catch (Exception ex) when (ex is SecurityException or UnauthorizedAccessException or IOException or ArgumentException)
            {
                result.Failed++;
                result.Errors.Add($"{issue.FullKey}: {ex.Message}");
            }
        }
        ActivityStore.Count(ActivityCounter.RegistryFixed, result.Fixed);
        Log.Flush();
        return result;
    }

    private static bool IsAllowed(RegIssue issue, Dictionary<string, (RegistryHive Hive, string Path)[]> roots)
    {
        if (!roots.TryGetValue(issue.CategoryId, out var allowed)) return false;
        foreach (var (hive, root) in allowed)
        {
            if (hive != issue.Hive) continue;
            bool same = string.Equals(issue.KeyPath, root, StringComparison.OrdinalIgnoreCase);
            bool under = issue.KeyPath.StartsWith(root + "\\", StringComparison.OrdinalIgnoreCase);
            // keys only UNDER the root; values may be in the root
            if (issue.Kind == RegIssueKind.DeleteKey ? under : same || under) return true;
        }
        return false;
    }

    private static void ApplyFix(RegIssue issue)
    {
        using var baseKey = RegistryKey.OpenBaseKey(issue.Hive, RegistryView.Registry64);
        switch (issue.Kind)
        {
            case RegIssueKind.DeleteKey:
            {
                int sep = issue.KeyPath.LastIndexOf('\\');
                using var parent = baseKey.OpenSubKey(issue.KeyPath[..sep], writable: true)
                                   ?? throw new IOException("The parent key does not exist.");
                parent.DeleteSubKeyTree(issue.KeyPath[(sep + 1)..], throwOnMissingSubKey: false);
                break;
            }
            case RegIssueKind.DeleteValue:
            {
                using var k = baseKey.OpenSubKey(issue.KeyPath, writable: true) ?? throw new IOException("The key does not exist.");
                k.DeleteValue(issue.ValueName!, throwOnMissingValue: false);
                break;
            }
            case RegIssueKind.ClearKey:
            {
                using var k = baseKey.OpenSubKey(issue.KeyPath, writable: true) ?? throw new IOException("The key does not exist.");
                foreach (var v in k.GetValueNames()) k.DeleteValue(v, false);
                foreach (var s in k.GetSubKeyNames()) k.DeleteSubKeyTree(s, false);
                break;
            }
        }
    }

    /// <summary>Exports keys ("HKLM\..." / "HKCU\...") into one backup in the backup folder; returns the keys that were saved</summary>
    public static HashSet<string> BackupKeys(IEnumerable<string> fullKeys, List<string> errors, out string? backupFile)
    {
        backupFile = null;
        var saved = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (!OperatingSystem.IsWindows()) return saved;
        Directory.CreateDirectory(BackupDirectory);
        var tmpDir = Path.Combine(Path.GetTempPath(), "purgia_reg_" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(tmpDir);
        var exports = new List<string>();
        try
        {
            int i = 0;
            foreach (var key in fullKeys.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                var file = Path.Combine(tmpDir, $"{i++}.reg");
                var (code, output) = RunReg($"export \"{key}\" \"{file}\" /y /reg:64");
                if (code == 0 && File.Exists(file)) { exports.Add(File.ReadAllText(file)); saved.Add(key); }
                else errors.Add($"Backup failed ({key}): {output.Trim()}");
            }
            if (exports.Count > 0)
            {
                backupFile = NewBackupFile("purgia_uninstall");
                File.WriteAllText(backupFile, MergeRegExports(exports), Encoding.Unicode);
                Log.Write($"REGBACKUP {backupFile}");
            }
        }
        finally
        {
            try { Directory.Delete(tmpDir, true); } catch { }
        }
        return saved;
    }

    /// <summary>Two backups in one second must not replace each other</summary>
    internal static string NewBackupFile(string prefix, string? folder = null)
    {
        folder ??= BackupDirectory;
        var name = $"{prefix}_{DateTime.Now:yyyy-MM-dd_HHmmss}";
        var file = Path.Combine(folder, name + ".reg");
        for (int i = 2; File.Exists(file); i++) file = Path.Combine(folder, $"{name}_{i}.reg");
        return file;
    }

    /// <summary>Merges reg exports (one header)</summary>
    public static string MergeRegExports(IEnumerable<string> exports)
    {
        const string header = "Windows Registry Editor Version 5.00";
        var sb = new StringBuilder();
        sb.Append(header).Append("\r\n\r\n");
        foreach (var e in exports)
        {
            var body = e.TrimStart('\uFEFF');
            if (body.StartsWith(header, StringComparison.Ordinal)) body = body[header.Length..];
            sb.Append(body.Trim('\r', '\n')).Append("\r\n\r\n");
        }
        return sb.ToString();
    }

    // ================================================================== Backups

    public static List<FileInfo> ListBackups()
    {
        try
        {
            return Directory.Exists(BackupDirectory)
                ? new DirectoryInfo(BackupDirectory).GetFiles("*.reg").OrderByDescending(f => f.LastWriteTimeUtc).ToList()
                : new List<FileInfo>();
        }
        catch { return new List<FileInfo>(); }
    }

    public static bool BackupTouchesLocalMachine(string file)
    {
        try { return File.ReadAllText(file).Contains("[HKEY_LOCAL_MACHINE", StringComparison.OrdinalIgnoreCase); }
        catch { return false; }
    }

    /// <summary>Restores a backup (reg.exe import)</summary>
    public static (bool Ok, string Message) RestoreBackup(string file)
    {
        if (!OperatingSystem.IsWindows()) return (false, "Windows only.");
        var (code, output) = RunReg($"import \"{file}\" /reg:64");
        Log.Write($"REGRESTORE {file} -> {code}");
        Log.Flush();
        return (code == 0, string.IsNullOrWhiteSpace(output) ? (code == 0 ? "The backup was restored." : $"reg.exe exited with code {code}.") : output.Trim());
    }

    private static (int Code, string Output) RunReg(string args)
    {
        var r = ProcessRunner.Run("reg.exe", args, TimeSpan.FromMinutes(1));
        return (r.Code, r.Text);
    }
}
