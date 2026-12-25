using System.Security;
using Microsoft.Win32;
using Purgia.Core.Util;

namespace Purgia.Core.RegistryCleaning;

public static partial class RegistryCleaner
{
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
}
