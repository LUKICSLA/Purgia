using System.Diagnostics;
using System.Security;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32;
using Purgia.Core.Util;

namespace Purgia.Core.RegistryCleaning;

public enum RegIssueKind
{
    /// <summary>Delete the whole key</summary>
    DeleteKey,
    /// <summary>Delete one value in the key</summary>
    DeleteValue,
    /// <summary>Empty the key (values and subkeys) - MRU history</summary>
    ClearKey,
}

/// <summary>One problem found in the registry</summary>
public sealed class RegIssue
{
    public required string CategoryId { get; init; }
    public required string CategoryName { get; init; }
    public required RegistryHive Hive { get; init; }
    public required string KeyPath { get; init; }
    public string? ValueName { get; init; }
    public required RegIssueKind Kind { get; init; }
    public required string Problem { get; init; }
    public string? Data { get; init; }

    public string HiveName => Hive == RegistryHive.LocalMachine ? "HKLM" : "HKCU";
    public string FullKey => $"{HiveName}\\{KeyPath}";
    public bool RequiresAdmin => Hive == RegistryHive.LocalMachine;
}

/// <summary>Registry check category</summary>
public sealed class RegCategory
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public required string Description { get; init; }
    public bool DefaultEnabled { get; init; } = true;
    public bool TouchesLocalMachine { get; init; }
    internal Func<CancellationToken, IEnumerable<RegIssue>> Scan { get; init; } = _ => Array.Empty<RegIssue>();

    /// <summary>Roots this category may delete under</summary>
    internal (RegistryHive Hive, string Path)[] Roots { get; init; } = Array.Empty<(RegistryHive, string)>();
}

public sealed class RegFixResult
{
    public int Fixed { get; set; }
    public int Failed { get; set; }
    public int SkippedNoBackup { get; set; }
    public string? BackupFile { get; set; }
    public List<string> Errors { get; } = new();
}

/// <summary>Conservative registry cleaner: only provably broken paths; backs up keys first</summary>
public static class RegistryCleaner
{
    private const string Uninstall = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";
    private const string UninstallWow = @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall";
    private const string Run = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run";
    private const string RunOnce = @"SOFTWARE\Microsoft\Windows\CurrentVersion\RunOnce";
    private const string RunWow = @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Run";
    private const string RunOnceWow = @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\RunOnce";
    private const string AppPaths = @"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths";
    private const string AppPathsWow = @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\App Paths";
    private const string MuiCache = @"Software\Classes\Local Settings\Software\Microsoft\Windows\Shell\MuiCache";
    private const string CompatStore = @"Software\Microsoft\Windows NT\CurrentVersion\AppCompatFlags\Compatibility Assistant\Store";
    private const string CompatLayers = @"Software\Microsoft\Windows NT\CurrentVersion\AppCompatFlags\Layers";
    private const string SharedDlls = @"SOFTWARE\Microsoft\Windows\CurrentVersion\SharedDLLs";
    private const string SharedDllsWow = @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\SharedDLLs";
    private const string InstallerFolders = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Installer\Folders";
    private const string HtmlHelp = @"SOFTWARE\Microsoft\Windows\HTML Help";
    private const string Help = @"SOFTWARE\Microsoft\Windows\Help";
    private const string HtmlHelpWow = @"SOFTWARE\WOW6432Node\Microsoft\Windows\HTML Help";
    private const string HelpWow = @"SOFTWARE\WOW6432Node\Microsoft\Windows\Help";
    private const string Explorer = @"Software\Microsoft\Windows\CurrentVersion\Explorer";

    private static readonly RegistryHive HKCU = RegistryHive.CurrentUser;
    private static readonly RegistryHive HKLM = RegistryHive.LocalMachine;

    public static string BackupDirectory { get; } = Path.Combine(Util.AppFolders.Data, "registry-backups");

    // ================================================================== Catalog

    public static List<RegCategory> Categories() => new()
    {
        new()
        {
            Id = "reg.uninstall", Name = "Orphaned uninstall entries",
            Description = "Programs in the “Installed apps” list whose uninstaller and folder no longer exist. Windows Installer (MSI) entries and system components are not checked.",
            TouchesLocalMachine = true,
            Roots = new[] { (HKCU, Uninstall), (HKLM, Uninstall), (HKLM, UninstallWow) },
            Scan = ct => ScanUninstall(ct),
        },
        new()
        {
            Id = "reg.run", Name = "Startup – missing programs",
            Description = "Run/RunOnce entries that start a file that no longer exists.",
            TouchesLocalMachine = true,
            Roots = new[] { (HKCU, Run), (HKCU, RunOnce), (HKLM, Run), (HKLM, RunOnce), (HKLM, RunWow), (HKLM, RunOnceWow) },
            Scan = ct => ScanValuesWithCommand("reg.run", "Startup – missing programs",
                new[] { (HKCU, Run), (HKCU, RunOnce), (HKLM, Run), (HKLM, RunOnce), (HKLM, RunWow), (HKLM, RunOnceWow) }, ct),
        },
        new()
        {
            Id = "reg.apppaths", Name = "App Paths",
            Description = "Program registrations for the Run command (Win+R) whose .exe no longer exists.",
            TouchesLocalMachine = true,
            Roots = new[] { (HKCU, AppPaths), (HKLM, AppPaths), (HKLM, AppPathsWow) },
            Scan = ct => ScanAppPaths(ct),
        },
        new()
        {
            Id = "reg.muicache", Name = "MUICache – names of removed programs",
            Description = "Windows remembers display names of programs that were run. Entries for files that no longer exist are useless.",
            Roots = new[] { (HKCU, MuiCache) },
            Scan = ct => ScanMuiCache(ct),
        },
        new()
        {
            Id = "reg.appcompat", Name = "Program compatibility entries",
            Description = "Compatibility Assistant and “Run in compatibility mode” settings for programs that no longer exist.",
            TouchesLocalMachine = true,
            Roots = new[] { (HKCU, CompatStore), (HKCU, CompatLayers), (HKLM, CompatLayers) },
            Scan = ct => ScanValueNamesAsPaths("reg.appcompat", "Program compatibility entries",
                new[] { (HKCU, CompatStore), (HKCU, CompatLayers), (HKLM, CompatLayers) }, directories: false, ct),
        },
        new()
        {
            Id = "reg.shareddlls", Name = "Shared DLLs – missing files",
            Description = "Shared library counters (SharedDLLs) for files that no longer exist.",
            TouchesLocalMachine = true,
            Roots = new[] { (HKLM, SharedDlls), (HKLM, SharedDllsWow) },
            Scan = ct => ScanValueNamesAsPaths("reg.shareddlls", "Shared DLLs – missing files",
                new[] { (HKLM, SharedDlls), (HKLM, SharedDllsWow) }, directories: false, ct),
        },
        new()
        {
            Id = "reg.help", Name = "Help files – missing",
            Description = "Registrations of .chm/.hlp files that no longer exist.",
            TouchesLocalMachine = true,
            Roots = new[] { (HKLM, HtmlHelp), (HKLM, Help), (HKLM, HtmlHelpWow), (HKLM, HelpWow) },
            Scan = ct => ScanHelp(ct),
        },
        new()
        {
            Id = "reg.installerfolders", Name = "Windows Installer folders – missing",
            Description = "Records of folders created by MSI installers that no longer exist.",
            DefaultEnabled = false, TouchesLocalMachine = true,
            Roots = new[] { (HKLM, InstallerFolders) },
            Scan = ct => ScanValueNamesAsPaths("reg.installerfolders", "Windows Installer folders – missing",
                new[] { (HKLM, InstallerFolders) }, directories: true, ct),
        },
        new()
        {
            Id = "reg.mru", Name = "Privacy – Run, address bar and dialog history",
            Description = "Clears the lists of recently typed commands (Win+R), Explorer paths, recent documents and last files in Open/Save dialogs.",
            DefaultEnabled = false,
            Roots = new[]
            {
                (HKCU, $@"{Explorer}\RunMRU"), (HKCU, $@"{Explorer}\TypedPaths"), (HKCU, $@"{Explorer}\RecentDocs"),
                (HKCU, $@"{Explorer}\ComDlg32\OpenSavePidlMRU"), (HKCU, $@"{Explorer}\ComDlg32\LastVisitedPidlMRU"),
            },
            Scan = ct => ScanMru(ct),
        },
    };

    // ================================================================== Path checks (testable)

    private static readonly string[] ExecutableExts = { ".exe", ".dll", ".com", ".bat", ".cmd", ".msc", ".cpl", ".scr", ".ocx", ".sys", ".lnk", ".ico", ".chm", ".hlp" };
    private static readonly Regex AbsoluteWinPath = new(@"^[A-Za-z]:[\\/]", RegexOptions.Compiled);

    /// <summary>File path from a command line, or null if not absolute local</summary>
    public static string? ExtractPath(string? command)
    {
        if (string.IsNullOrWhiteSpace(command)) return null;
        var s = Environment.ExpandEnvironmentVariables(command).Trim().TrimStart('@');

        string candidate;
        if (s.StartsWith('"'))
        {
            int end = s.IndexOf('"', 1);
            candidate = end > 1 ? s.Substring(1, end - 1) : s.Trim('"');
        }
        else
        {
            candidate = s;
            int best = -1;
            foreach (var ext in ExecutableExts)
            {
                int i = 0;
                while ((i = s.IndexOf(ext, i, StringComparison.OrdinalIgnoreCase)) >= 0)
                {
                    int after = i + ext.Length;
                    if (after == s.Length || s[after] is ' ' or ',' or '\t')
                    {
                        if (best < 0 || after < best) best = after;
                        break;
                    }
                    i = after;
                }
            }
            if (best > 0) candidate = s[..best];
            else if (s.Contains(' ')) return null; // ambiguous - better nothing
            else candidate = s;
        }

        candidate = candidate.Trim().TrimEnd(',');
        return AbsoluteWinPath.IsMatch(candidate) ? candidate : null;
    }

    /// <summary>MUICache value -> exe path</summary>
    public static string? MuiCacheValueToPath(string valueName)
    {
        foreach (var suffix in new[] { ".FriendlyAppName", ".ApplicationCompany" })
            if (valueName.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
            {
                var p = valueName[..^suffix.Length];
                return AbsoluteWinPath.IsMatch(p) ? p : null;
            }
        return null;
    }

    /// <summary>Connected local fixed drive</summary>
    private static bool IsVerifiableLocation(string path)
    {
        if (!AbsoluteWinPath.IsMatch(path)) return false;
        try
        {
            var root = path[..3];
            var di = new DriveInfo(root);
            return di.DriveType == DriveType.Fixed && di.IsReady;
        }
        catch { return false; }
    }

    private static bool IsMissingFile(string? path) => path is not null && IsProvablyMissing(path);
    private static bool IsMissingDirectory(string? path) => path is not null && IsProvablyMissing(path);

    /// <summary>True only if provably missing (File.Exists is false on access denied too)</summary>
    private static bool IsProvablyMissing(string path)
    {
        if (!IsVerifiableLocation(path)) return false;
        try
        {
            path = Path.GetFullPath(path).TrimEnd('\\');
            if (File.Exists(path) || Directory.Exists(path)) return false;

            var parent = Path.GetDirectoryName(path);
            while (parent is not null && !Directory.Exists(parent)) parent = Path.GetDirectoryName(parent);
            if (parent is null) return false;

            var next = path[parent.Length..].TrimStart('\\').Split('\\')[0];
            if (next.Length == 0 || next.IndexOfAny(new[] { '*', '?' }) >= 0) return false;
            return !Directory.EnumerateFileSystemEntries(parent, next).Any();
        }
        catch
        {
            return false; // inaccessible -> unverifiable -> do not report
        }
    }

    // ================================================================== Scanners

    private static RegistryKey? Open(RegistryHive hive, string path, bool writable = false)
    {
        try { return RegistryKey.OpenBaseKey(hive, RegistryView.Registry64).OpenSubKey(path, writable); }
        catch (Exception ex) when (ex is SecurityException or UnauthorizedAccessException or IOException) { return null; }
    }

    private static string? GetString(RegistryKey key, string name)
    {
        try { return key.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames)?.ToString(); }
        catch { return null; }
    }

    private static string[] SafeValueNames(RegistryKey key) { try { return key.GetValueNames(); } catch { return Array.Empty<string>(); } }
    private static string[] SafeSubKeyNames(RegistryKey key) { try { return key.GetSubKeyNames(); } catch { return Array.Empty<string>(); } }

    private static IEnumerable<RegIssue> ScanUninstall(CancellationToken ct)
    {
        if (!OperatingSystem.IsWindows()) yield break;
        foreach (var (hive, root) in new[] { (HKCU, Uninstall), (HKLM, Uninstall), (HKLM, UninstallWow) })
        {
            using var key = Open(hive, root);
            if (key is null) continue;
            foreach (var sub in SafeSubKeyNames(key))
            {
                ct.ThrowIfCancellationRequested();
                using var k = Open(hive, $@"{root}\{sub}");
                if (k is null) continue;

                var name = GetString(k, "DisplayName");
                if (string.IsNullOrWhiteSpace(name)) continue;
                if (GetString(k, "SystemComponent") == "1" || GetString(k, "WindowsInstaller") == "1") continue;

                var exe = ExtractPath(GetString(k, "UninstallString"));
                if (!IsMissingFile(exe)) continue;

                var loc = GetString(k, "InstallLocation");
                if (!string.IsNullOrWhiteSpace(loc))
                {
                    var l = Environment.ExpandEnvironmentVariables(loc).Trim('"', ' ');
                    if (!IsMissingDirectory(l)) continue; // the program folder still exists - better leave it
                }

                yield return new RegIssue
                {
                    CategoryId = "reg.uninstall", CategoryName = "Orphaned uninstall entries",
                    Hive = hive, KeyPath = $@"{root}\{sub}", Kind = RegIssueKind.DeleteKey,
                    Problem = $"“{name}” – uninstaller does not exist", Data = exe,
                };
            }
        }
    }

    private static IEnumerable<RegIssue> ScanValuesWithCommand(string catId, string catName,
        (RegistryHive Hive, string Path)[] keys, CancellationToken ct)
    {
        if (!OperatingSystem.IsWindows()) yield break;
        foreach (var (hive, path) in keys)
        {
            using var k = Open(hive, path);
            if (k is null) continue;
            foreach (var v in SafeValueNames(k))
            {
                ct.ThrowIfCancellationRequested();
                if (string.IsNullOrEmpty(v)) continue;
                var data = GetString(k, v);
                var exe = ExtractPath(data);
                if (!IsMissingFile(exe)) continue;
                yield return new RegIssue
                {
                    CategoryId = catId, CategoryName = catName, Hive = hive, KeyPath = path, ValueName = v,
                    Kind = RegIssueKind.DeleteValue, Problem = $"“{v}” – file does not exist", Data = data,
                };
            }
        }
    }

    private static IEnumerable<RegIssue> ScanAppPaths(CancellationToken ct)
    {
        if (!OperatingSystem.IsWindows()) yield break;
        foreach (var (hive, root) in new[] { (HKCU, AppPaths), (HKLM, AppPaths), (HKLM, AppPathsWow) })
        {
            using var key = Open(hive, root);
            if (key is null) continue;
            foreach (var sub in SafeSubKeyNames(key))
            {
                ct.ThrowIfCancellationRequested();
                using var k = Open(hive, $@"{root}\{sub}");
                if (k is null) continue;
                var exe = ExtractPath(GetString(k, ""));
                if (!IsMissingFile(exe)) continue;
                yield return new RegIssue
                {
                    CategoryId = "reg.apppaths", CategoryName = "App Paths",
                    Hive = hive, KeyPath = $@"{root}\{sub}", Kind = RegIssueKind.DeleteKey,
                    Problem = $"{sub} – file does not exist", Data = exe,
                };
            }
        }
    }

    private static IEnumerable<RegIssue> ScanMuiCache(CancellationToken ct)
    {
        if (!OperatingSystem.IsWindows()) yield break;
        using var k = Open(HKCU, MuiCache);
        if (k is null) yield break;
        foreach (var v in SafeValueNames(k))
        {
            ct.ThrowIfCancellationRequested();
            var p = MuiCacheValueToPath(v);
            if (!IsMissingFile(p)) continue;
            yield return new RegIssue
            {
                CategoryId = "reg.muicache", CategoryName = "MUICache – names of removed programs",
                Hive = HKCU, KeyPath = MuiCache, ValueName = v, Kind = RegIssueKind.DeleteValue,
                Problem = $"{Path.GetFileName(p)} – file does not exist", Data = GetString(k, v),
            };
        }
    }

    private static IEnumerable<RegIssue> ScanValueNamesAsPaths(string catId, string catName,
        (RegistryHive Hive, string Path)[] keys, bool directories, CancellationToken ct)
    {
        if (!OperatingSystem.IsWindows()) yield break;
        foreach (var (hive, path) in keys)
        {
            using var k = Open(hive, path);
            if (k is null) continue;
            foreach (var v in SafeValueNames(k))
            {
                ct.ThrowIfCancellationRequested();
                if (!AbsoluteWinPath.IsMatch(v)) continue;
                var p = Environment.ExpandEnvironmentVariables(v).TrimEnd('\\');
                bool missing = directories ? IsMissingDirectory(p) : IsMissingFile(p);
                if (!missing) continue;
                yield return new RegIssue
                {
                    CategoryId = catId, CategoryName = catName, Hive = hive, KeyPath = path, ValueName = v,
                    Kind = RegIssueKind.DeleteValue,
                    Problem = $"{(directories ? "Folder" : "File")} does not exist", Data = v,
                };
            }
        }
    }

    private static IEnumerable<RegIssue> ScanHelp(CancellationToken ct)
    {
        if (!OperatingSystem.IsWindows()) yield break;
        foreach (var path in new[] { HtmlHelp, Help, HtmlHelpWow, HelpWow })
        {
            using var k = Open(HKLM, path);
            if (k is null) continue;
            foreach (var v in SafeValueNames(k))
            {
                ct.ThrowIfCancellationRequested();
                var dir = GetString(k, v);
                if (string.IsNullOrWhiteSpace(v) || string.IsNullOrWhiteSpace(dir)) continue;
                var full = Path.Combine(Environment.ExpandEnvironmentVariables(dir), v);
                if (!IsMissingFile(full)) continue;
                yield return new RegIssue
                {
                    CategoryId = "reg.help", CategoryName = "Help files – missing",
                    Hive = HKLM, KeyPath = path, ValueName = v, Kind = RegIssueKind.DeleteValue,
                    Problem = $"{v} – file does not exist", Data = full,
                };
            }
        }
    }

    private static IEnumerable<RegIssue> ScanMru(CancellationToken ct)
    {
        if (!OperatingSystem.IsWindows()) yield break;
        var lists = new (string Path, string Name)[]
        {
            ($@"{Explorer}\RunMRU", "Run command history (Win+R)"),
            ($@"{Explorer}\TypedPaths", "Explorer address bar history"),
            ($@"{Explorer}\RecentDocs", "Recent documents"),
            ($@"{Explorer}\ComDlg32\OpenSavePidlMRU", "Last files in Open/Save dialogs"),
            ($@"{Explorer}\ComDlg32\LastVisitedPidlMRU", "Last folders in Open/Save dialogs"),
        };
        foreach (var (path, name) in lists)
        {
            ct.ThrowIfCancellationRequested();
            using var k = Open(HKCU, path);
            if (k is null) continue;
            int count = SafeValueNames(k).Length + SafeSubKeyNames(k).Length;
            if (count == 0) continue;
            yield return new RegIssue
            {
                CategoryId = "reg.mru", CategoryName = "Privacy – Run, address bar and dialog history",
                Hive = HKCU, KeyPath = path, Kind = RegIssueKind.ClearKey,
                Problem = $"{name} ({count} {(count == 1 ? "item" : "items")})",
            };
        }
    }

    /// <summary>Runs the categories and returns the problems</summary>
    public static List<RegIssue> Scan(IEnumerable<RegCategory> categories, Action<string>? progress, CancellationToken ct)
    {
        var all = new List<RegIssue>();
        foreach (var c in categories)
        {
            ct.ThrowIfCancellationRequested();
            progress?.Invoke(c.Name);
            LiveLog.Section($"Registry: {c.Name}");
            int before = all.Count;
            foreach (var issue in c.Scan(ct))
            {
                all.Add(issue);
                LiveLog.Info($"{issue.Problem}  ({issue.FullKey})");
            }
            LiveLog.Done($"{c.Name}: {all.Count - before:N0} findings");
        }
        return all;
    }

    // ================================================================== Fix with backup

    /// <summary>Fixes problems; keys that could not be backed up are skipped</summary>
    public static RegFixResult Fix(IReadOnlyList<RegIssue> issues, Action<string>? progress, CancellationToken ct)
    {
        var result = new RegFixResult();
        if (!OperatingSystem.IsWindows() || issues.Count == 0) return result;

        var allowedRoots = Categories().ToDictionary(c => c.Id, c => c.Roots);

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

        // 2) fix
        foreach (var issue in issues)
        {
            ct.ThrowIfCancellationRequested();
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
        try
        {
            var psi = new ProcessStartInfo(Util.SystemExe.Find("reg.exe"), args)
            {
                UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardOutput = true, RedirectStandardError = true,
            };
            using var p = Process.Start(psi)!;
            var stdout = p.StandardOutput.ReadToEndAsync();
            var stderr = p.StandardError.ReadToEndAsync();
            if (!p.WaitForExit(60_000)) { try { p.Kill(); } catch { } return (-1, "Timed out."); }
            return (p.ExitCode, (stdout.Result + " " + stderr.Result).Trim());
        }
        catch (Exception ex)
        {
            return (-1, ex.Message);
        }
    }
}
