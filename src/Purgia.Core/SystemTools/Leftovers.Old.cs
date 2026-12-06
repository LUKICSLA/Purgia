using System.Text.RegularExpressions;
using Microsoft.Win32;
using Purgia.Core.IO;
using Purgia.Core.RegistryCleaning;
using Purgia.Core.Util;

namespace Purgia.Core.SystemTools;

/// <summary>Leftovers of programs uninstalled long ago - nothing installed owns them any more</summary>
public static partial class Leftovers
{
    // folders that belong to Windows, runtimes and drivers, never offered
    private static readonly string[] OldSkipPrefixes =
    {
        "microsoft", "windows", "commonfiles", "internetexplorer", "msbuild", "referenceassemblies", "dotnet", "packages", "packagecache",
        "temp", "purgia", "uninstallinformation", "modifiablewindowsapps", "windowsapps", "regid", "nvidia", "intel", "amd", "realtek",
        "crashdumps", "d3dscache", "connecteddevicesplatform", "comms", "history", "programs", "fontcache", "identities", "virtualstore",
        "publishers", "peernetworking", "ssh", "softwaredistribution", "usoshared", "usoprivate", "packagemanagement", "applicationdata",
        "templates", "desktop", "documents", "startmenu", "favorites", "ssl", "vmware", "oracle", "java", "nuget", "npm", "pip", "python",
        "github", "git", "docker", "wsl", "lxss", "jetbrains", "visualstudio", "vs", "azure", "onedrive", "teams", "edge", "chrome", "google",
        "mozilla", "firefox", "steam", "epicgames", "unity", "adobe", "apple", "logitech", "razer", "corsair", "dell", "hp", "lenovo", "asus",
        "msi", "acer", "dolby", "waves", "nahimic", "synaptics", "elan", "qualcomm", "broadcom", "killer", "defender", "security",
    };

    private static readonly Regex AbsolutePath = new(@"^""?([A-Za-z]):\\[^""<>|*?]+", RegexOptions.Compiled);

    /// <summary>Normalized names of everything installed: program names, publishers, folder names</summary>
    public static HashSet<string> KnownNames(IEnumerable<InstalledApp> apps)
    {
        var known = new HashSet<string>(StringComparer.Ordinal);
        void Add(string s) { var n = Normalize(s); if (n.Length >= 3) known.Add(n); }
        foreach (var a in apps)
        {
            foreach (var k in NameKeys(a.Name, a.Publisher)) known.Add(k);
            var pub = CleanPublisher(a.Publisher);
            Add(pub);
            Add(pub.Split(' ')[0]);
            Add(CleanName(a.Name).Split(' ')[0]);
            foreach (var p in new[] { a.InstallLocation, Path.GetDirectoryName(a.DisplayIcon.Split(',')[0]) ?? "", a.IsMsi ? "" : Path.GetDirectoryName(a.UninstallerPath) ?? "" })
                foreach (var seg in p.Split('\\', '/').Skip(1)) Add(seg);
        }
        return known;
    }

    /// <summary>The folder name belongs to something installed or to Windows</summary>
    public static bool IsKnownName(string folderName, HashSet<string> known)
    {
        var n = Normalize(folderName);
        if (n.Length < 3 || n.All(char.IsDigit)) return true;
        if (OldSkipPrefixes.Any(p => n.StartsWith(p, StringComparison.Ordinal))) return true;
        if (known.Contains(n)) return true;
        // "code" inside "visualstudiocode", "zoomworkplace" containing "zoom"
        return known.Any(k => (k.Length >= 4 && n.Contains(k, StringComparison.Ordinal)) || (n.Length >= 4 && k.Contains(n, StringComparison.Ordinal)));
    }

    /// <summary>Folders and settings left by programs that are no longer installed</summary>
    public static List<Leftover> FindOldFolders(IReadOnlyList<Root> roots, HashSet<string> known, IReadOnlyCollection<string> others,
        TimeSpan quietFor, DateTime nowUtc, CancellationToken ct = default)
    {
        var result = new List<Leftover>();
        var rootPaths = roots.Select(r => SafeNormalize(r.Path)).Where(p => p.Length > 0).ToList();
        foreach (var root in roots)
            foreach (var dir in SafeDirs(root.Path))
            {
                ct.ThrowIfCancellationRequested();
                var name = Path.GetFileName(dir);
                if (IsKnownName(name, known) || !IsDeletableFolder(SafeNormalize(dir), rootPaths, others)) continue;
                try { if ((new DirectoryInfo(dir).Attributes & (FileAttributes.Hidden | FileAttributes.System)) != 0) continue; }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { continue; }

                var (bytes, files, newest) = SafeWalker.MeasureTree(dir, ct);
                bool hasExe = HasExe(dir);
                if (root.Strong)
                {
                    // a program folder with programs in it may be a portable app - only empty or exe-less folders are offered
                    if (hasExe) continue;
                    result.Add(new Leftover
                    {
                        Kind = LeftoverKind.Folder, Path = SafeNormalize(dir), Size = bytes,
                        Confidence = files == 0 ? LeftoverConfidence.High : LeftoverConfidence.Medium,
                        Reason = files == 0 ? "Empty program folder" : "Program folder without programs, no installed program uses it",
                    });
                }
                else
                {
                    // data folders still in use are never offered
                    if (files > 0 && nowUtc - newest < quietFor) continue;
                    result.Add(new Leftover
                    {
                        Kind = LeftoverKind.Folder, Path = SafeNormalize(dir), Size = bytes,
                        Confidence = files == 0 ? LeftoverConfidence.High : LeftoverConfidence.Medium,
                        Reason = files == 0 ? "Empty data folder" : $"Data of an uninstalled program, unused since {newest.ToLocalTime():d MMM yyyy}",
                    });
                }
            }
        return result;
    }

    private static bool HasExe(string dir)
    {
        try
        {
            return Directory.EnumerateFiles(dir, "*.exe", new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 3, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint }).Any();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return true; }
    }

    /// <summary>Path inside a registry value that points to a fixed drive which exists ("C:\...")</summary>
    public static string? PathIn(string? value)
    {
        if (value is null) return null;
        var m = AbsolutePath.Match(value.Trim());
        if (!m.Success) return null;
        var path = RegistryCleaner.ExtractPath(value) ?? m.Value.Trim('"');
        try
        {
            var drive = new DriveInfo(m.Groups[1].Value);
            return drive.IsReady && drive.DriveType == DriveType.Fixed ? path : null;
        }
        catch (ArgumentException) { return null; }
    }

    /// <summary>Everything that only refers to deleted places: registry settings, shortcuts, empty Start menu folders</summary>
    public static async Task<List<Leftover>> FindOldAsync(IReadOnlyList<InstalledApp> apps, Action<string>? onLine, CancellationToken ct)
    {
        var known = KnownNames(apps);
        var others = OtherAppPaths(apps, null);
        onLine?.Invoke("Looking for folders of uninstalled programs");
        var all = await Task.Run(() => FindOldFolders(DefaultRoots(), known, others, TimeSpan.FromDays(180), DateTime.UtcNow, ct), ct);
        if (OperatingSystem.IsWindows())
        {
            onLine?.Invoke("Looking for settings that point to deleted folders");
            all.AddRange(await Task.Run(() => FindOldRegistry(known), ct));
            onLine?.Invoke("Looking for broken shortcuts");
            all.AddRange(await Task.Run(() => FindBrokenShortcuts(ct), ct));
        }
        Log.Write($"OLD LEFTOVERS: {all.Count} found");
        return all.OrderBy(l => l.Confidence).ThenBy(l => l.Kind).ThenBy(l => l.Path, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>Software\X keys of unknown programs whose every path points to something deleted</summary>
    private static List<Leftover> FindOldRegistry(HashSet<string> known)
    {
        var result = new List<Leftover>();
        foreach (var (_, prefix, software) in SoftwareRoots)
        {
            using var sw = Open($"{prefix}\\{software}");
            if (sw is null) continue;
            foreach (var name in SafeSubKeys(sw))
            {
                if (RegistrySkip.Contains(name) || IsKnownName(name, known)) continue;
                using var k = Sub(sw, name);
                if (k is null) continue;
                var paths = new List<string>();
                Collect(k, paths, depth: 0);
                if (paths.Count > 0 && paths.All(p => !File.Exists(p) && !Directory.Exists(p)))
                    result.Add(new Leftover
                    {
                        Kind = LeftoverKind.RegistryKey, Path = $"{prefix}\\{software}\\{name}", Confidence = LeftoverConfidence.Medium,
                        Reason = $"Settings of an uninstalled program, they point to {paths[0]}",
                    });
            }
        }
        return result;
    }

    private static void Collect(RegistryKey k, List<string> paths, int depth)
    {
        try
        {
            foreach (var v in k.GetValueNames())
                if (k.GetValueKind(v) is RegistryValueKind.String or RegistryValueKind.ExpandString && PathIn(k.GetValue(v)?.ToString()) is { } p)
                    paths.Add(p);
            if (depth >= 1) return;
            foreach (var sub in k.GetSubKeyNames().Take(40))
            {
                using var s = Sub(k, sub);
                if (s is not null) Collect(s, paths, depth + 1);
            }
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException) { }
    }

    /// <summary>Shortcuts on the desktop and in the Start menu that lead nowhere, and Start menu folders left empty</summary>
    private static List<Leftover> FindBrokenShortcuts(CancellationToken ct)
    {
        var result = new List<Leftover>();
        var dirs = new[]
        {
            Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory),
            Environment.GetFolderPath(Environment.SpecialFolder.Programs), Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms),
        }.Where(d => d.Length > 0 && Directory.Exists(d)).ToList();
        foreach (var dir in dirs)
        {
            List<string> lnks;
            try { lnks = Directory.EnumerateFiles(dir, "*.lnk", new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 3, IgnoreInaccessible = true }).ToList(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { continue; }
            foreach (var lnk in lnks)
            {
                ct.ThrowIfCancellationRequested();
                string? target;
                try { target = ShortcutTarget(File.ReadAllBytes(lnk)); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { continue; }
                if (target is null || PathIn(target) is null || File.Exists(target) || Directory.Exists(target)) continue;
                result.Add(new Leftover { Kind = LeftoverKind.File, Path = lnk, Confidence = LeftoverConfidence.High, Reason = $"Broken shortcut to {target}" });
            }
        }
        foreach (var programs in dirs.Skip(2))
            foreach (var dir in SafeDirs(programs))
            {
                try
                {
                    var files = Directory.GetFiles(dir, "*", SearchOption.AllDirectories);
                    // at least one broken shortcut and nothing else that works
                    if (files.Any(f => result.Any(r => SamePath(r.Path, f))) &&
                        files.All(f => result.Any(r => SamePath(r.Path, f)) || Path.GetFileName(f).Equals("desktop.ini", StringComparison.OrdinalIgnoreCase)))
                    {
                        result.RemoveAll(r => PathSafety.IsSameOrUnder(r.Path, dir));
                        result.Add(new Leftover { Kind = LeftoverKind.Folder, Path = dir, Confidence = LeftoverConfidence.High, Reason = "Start menu folder with no working shortcut" });
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
        return result;
    }
}
