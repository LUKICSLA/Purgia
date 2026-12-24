using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Win32;
using Purgia.Core.IO;
using Purgia.Core.RegistryCleaning;
using Purgia.Core.Util;

namespace Purgia.Core.SystemTools;

public enum LeftoverKind { Folder, File, RegistryKey, RegistryValue, Service, Task }

/// <summary>High = surely the app's (checked by default), Medium = matched by name only</summary>
public enum LeftoverConfidence { High, Medium }

/// <summary>Something an uninstalled program left behind</summary>
public sealed class Leftover
{
    public required LeftoverKind Kind { get; init; }
    /// <summary>Folder or file path, "HKLM\..." key, service name, or task path + name</summary>
    public required string Path { get; init; }
    public string? ValueName { get; init; }
    public required LeftoverConfidence Confidence { get; set; }
    public string Reason { get; init; } = "";
    public long Size { get; set; }

    public string Id => $"{Kind}|{Path}|{ValueName}".ToLowerInvariant();
    public bool RequiresAdmin => Kind is LeftoverKind.Service or LeftoverKind.Task
        || Path.StartsWith("HKLM", StringComparison.OrdinalIgnoreCase)
        || (Kind is LeftoverKind.Folder or LeftoverKind.File && !Leftovers.IsUserPath(Path));
}

/// <summary>What is known about a program whose leftovers are searched</summary>
public sealed class LeftoverTarget
{
    public required string Name { get; init; }
    public string Publisher { get; init; } = "";
    public string InstallLocation { get; init; } = "";
    /// <summary>Uninstall key "HKLM\..." / "HKCU\..." (empty when unknown)</summary>
    public string UninstallKey { get; init; } = "";
    /// <summary>Exes known to belong to the program (icon, uninstaller)</summary>
    public List<string> Exes { get; init; } = new();
    public InstallTrace? Trace { get; init; }

    public static LeftoverTarget FromApp(InstalledApp app, InstallTrace? trace) => new()
    {
        Name = app.Name, Publisher = app.Publisher, InstallLocation = app.InstallLocation, UninstallKey = app.KeyId, Trace = trace,
        Exes = new[] { app.DisplayIcon.Split(',')[0], app.IsMsi ? "" : app.UninstallerPath }
            .Where(e => e.Length > 0 && e.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)).ToList(),
    };
}

/// <summary>Finds and removes what a program leaves behind after its uninstaller ran</summary>
public static partial class Leftovers
{
    // names too general to match a folder or key by themselves
    private static readonly HashSet<string> Generic = new(StringComparer.Ordinal)
    {
        "microsoft", "windows", "common", "commonfiles", "programs", "program", "temp", "tmp", "cache", "caches", "data", "packages", "package",
        "app", "apps", "application", "applications", "setup", "install", "installer", "update", "updates", "updater", "tools", "tool", "bin",
        "google", "intel", "nvidia", "amd", "adobe", "apple", "mozilla", "oracle", "java", "python", "steam", "games", "game", "software",
        "users", "user", "default", "public", "system", "shared", "logs", "log", "config", "settings", "plugins", "driver", "drivers",
        "inc", "llc", "ltd", "corporation", "corp", "company", "team", "studio", "studios", "client", "service", "services", "helper",
    };

    private static readonly HashSet<string> RegistrySkip = new(StringComparer.OrdinalIgnoreCase)
    {
        "Microsoft", "Classes", "Policies", "Wow6432Node", "Clients", "RegisteredApplications", "ODBC", "Windows", "Intel", "WOW6432Node",
    };

    private static readonly Regex Version = new(@"\b[vV]?\d+([._]\d+)+[a-z]?\b|\b\d{4}\b", RegexOptions.Compiled);
    private static readonly Regex Noise = new(@"\((.*?)\)|\[(.*?)\]|\b(x64|x86|amd64|arm64|64-bit|32-bit|64bit|32bit|win64|win32|en-us|version)\b",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex CompanySuffix = new(@"[,.]?\s+(inc|llc|ltd|limited|gmbh|ag|s\.?r\.?o|a\.?s|corp|corporation|co|company|b\.?v|s\.?a|oy|ab)\.?$",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    /// <summary>Lower-case letters and digits only: "7-Zip 23.01 (x64)" -> "7zip2301x64"</summary>
    public static string Normalize(string s)
    {
        var sb = new StringBuilder(s.Length);
        foreach (var c in s) if (char.IsLetterOrDigit(c)) sb.Append(char.ToLowerInvariant(c));
        return sb.ToString();
    }

    /// <summary>Name without version, architecture and bracketed parts: "7-Zip 23.01 (x64)" -> "7-Zip"</summary>
    public static string CleanName(string name)
    {
        var s = Noise.Replace(name, " ");
        s = Version.Replace(s, " ");
        s = Regex.Replace(s, @"\s+", " ").Trim(' ', '-', '_', '.', ',');
        return s.Length == 0 ? name.Trim() : s;
    }

    public static string CleanPublisher(string publisher)
    {
        var s = publisher.Trim();
        for (int i = 0; i < 2; i++) s = CompanySuffix.Replace(s, "").Trim(' ', ',', '.');
        return s;
    }

    public static bool IsGeneric(string normalized) => normalized.Length < 3 || Generic.Contains(normalized) || normalized.All(char.IsDigit);

    /// <summary>Normalized names a folder or key of the program can have</summary>
    public static List<string> NameKeys(string name, string publisher)
    {
        var keys = new List<string>();
        void Add(string s) { var n = Normalize(s); if (!IsGeneric(n) && !keys.Contains(n)) keys.Add(n); }
        var clean = CleanName(name);
        Add(clean);
        var pub = CleanPublisher(publisher);
        // "Mozilla Firefox" by Mozilla -> also "Firefox"
        foreach (var p in new[] { pub, pub.Split(' ')[0] })
            if (p.Length > 0 && clean.StartsWith(p + " ", StringComparison.OrdinalIgnoreCase))
                Add(clean[(p.Length + 1)..]);
        Add(name);
        return keys;
    }

    public static string PublisherKey(string publisher)
    {
        var n = Normalize(CleanPublisher(publisher));
        return IsGeneric(n) ? "" : n;
    }

    /// <summary>Tracking records everything that appeared while the installer ran, also an update of another program;
    /// only what is named like the program or its publisher is surely its own</summary>
    public static LeftoverConfidence TraceConfidence(LeftoverTarget t, string path, string? valueName = null)
    {
        if (t.InstallLocation.Length > 0 && PathSafety.IsSameOrUnder(path, t.InstallLocation)) return LeftoverConfidence.High;
        var keys = NameKeys(t.Name, t.Publisher);
        keys.AddRange(keys.Select(k => k.TrimEnd('0', '1', '2', '3', '4', '5', '6', '7', '8', '9')).Where(k => !IsGeneric(k)).ToList()); // "Painter 5" -> Painter
        if (PublisherKey(t.Publisher) is { Length: > 0 } publisher) keys.Add(publisher);
        var names = path.Split('\\', '/').TakeLast(2).Append(valueName ?? "").Select(Normalize);
        return names.Any(n => keys.Any(k => n == k || k.Length >= 4 && n.Contains(k))) ? LeftoverConfidence.High : LeftoverConfidence.Medium;
    }

    private static string TraceReason(LeftoverConfidence c) => c == LeftoverConfidence.High
        ? "Created by the installation (tracked)" : "Appeared during the installation (tracked), may belong to another program";

    private static Leftover Traced(LeftoverTarget t, TraceItem item)
    {
        var c = TraceConfidence(t, item.Path, item.ValueName);
        return new Leftover { Kind = item.Kind, Path = item.Path, ValueName = item.ValueName, Confidence = c, Reason = TraceReason(c) };
    }

    // ------------------------------------------------------------------ folders

    public sealed record Root(string Path, bool Strong);

    /// <summary>Where programs keep files; Strong = a name match there is almost surely the program's</summary>
    public static List<Root> DefaultRoots()
    {
        string F(Environment.SpecialFolder f) => Environment.GetFolderPath(f);
        var local = F(Environment.SpecialFolder.LocalApplicationData);
        var roots = new List<Root>
        {
            new(F(Environment.SpecialFolder.ProgramFiles), true),
            new(F(Environment.SpecialFolder.ProgramFilesX86), true),
            new(System.IO.Path.Combine(local, "Programs"), true),
            new(F(Environment.SpecialFolder.CommonApplicationData), false),
            new(F(Environment.SpecialFolder.ApplicationData), false),
            new(local, false),
            new(System.IO.Path.Combine(System.IO.Path.GetDirectoryName(local) ?? local, "LocalLow"), false),
        };
        return roots.Where(r => r.Path.Length > 0).GroupBy(r => r.Path, StringComparer.OrdinalIgnoreCase).Select(g => g.First()).ToList();
    }

    internal static bool IsUserPath(string path)
    {
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return profile.Length > 0 && PathSafety.IsSameOrUnder(path, profile);
    }

    /// <summary>Program folders that are left; others = folders and exes of the other installed programs (never touched)</summary>
    public static List<Leftover> FindFolders(LeftoverTarget t, IReadOnlyList<Root> roots, IReadOnlyCollection<string> others, CancellationToken ct = default)
    {
        var found = new Dictionary<string, Leftover>(StringComparer.OrdinalIgnoreCase);
        var keys = NameKeys(t.Name, t.Publisher);
        var pubKey = PublisherKey(t.Publisher);
        var rootPaths = roots.Select(r => SafeNormalize(r.Path)).Where(p => p.Length > 0).ToList();

        void Add(string path, LeftoverConfidence c, string reason)
        {
            path = SafeNormalize(path);
            if (path.Length == 0 || !Directory.Exists(path) || !IsDeletableFolder(path, rootPaths, others)) return;
            if (found.TryGetValue(path, out var had))
            {
                if (c < had.Confidence) had.Confidence = c;
                return;
            }
            found[path] = new Leftover { Kind = LeftoverKind.Folder, Path = path, Confidence = c, Reason = reason };
        }

        // the folder the program said it was installed in
        if (t.InstallLocation.Length > 0) Add(t.InstallLocation, LeftoverConfidence.High, "Installation folder");

        // folders of its own exes: the highest ancestor named like the program, else the exe folder
        foreach (var exe in t.Exes)
        {
            var dir = System.IO.Path.GetDirectoryName(exe);
            if (dir is null || !rootPaths.Any(r => PathSafety.IsSameOrUnder(dir, r) && !SamePath(dir, r))) continue;
            string? best = null;
            for (var d = dir; d is not null && !rootPaths.Any(r => SamePath(d, r)); d = System.IO.Path.GetDirectoryName(d))
                if (keys.Contains(Normalize(System.IO.Path.GetFileName(d)))) best = d;
            Add(best ?? dir, LeftoverConfidence.High, "Folder of the program's files");
        }

        // folders named like the program, directly or under its publisher
        foreach (var root in roots)
        {
            ct.ThrowIfCancellationRequested();
            var conf = root.Strong ? LeftoverConfidence.High : LeftoverConfidence.Medium;
            foreach (var dir in SafeDirs(root.Path))
            {
                var n = Normalize(System.IO.Path.GetFileName(dir));
                if (keys.Contains(n)) Add(dir, conf, "Named like the program");
                else if (pubKey.Length > 0 && n == pubKey)
                    foreach (var sub in SafeDirs(dir))
                        if (keys.Contains(Normalize(System.IO.Path.GetFileName(sub)))) Add(sub, conf, "Named like the program, in the publisher's folder");
            }
        }

        // traced at install time
        foreach (var item in t.Trace?.Items ?? new())
            if (item.Kind == LeftoverKind.Folder && TraceConfidence(t, item.Path) is var c) Add(item.Path, c, TraceReason(c));

        // keep only the top-most folders
        var list = found.Values.OrderBy(l => l.Path.Length).ToList();
        var result = new List<Leftover>();
        foreach (var l in list)
            if (!result.Any(r => PathSafety.IsSameOrUnder(l.Path, r.Path))) result.Add(l);
        foreach (var r in result) r.Size = SafeWalker.MeasureTree(r.Path, ct).Bytes;
        return result;
    }

    private static bool SamePath(string a, string b) => string.Equals(SafeNormalize(a), SafeNormalize(b), StringComparison.OrdinalIgnoreCase);

    private static string SafeNormalize(string p)
    {
        try { return p.Length == 0 ? "" : PathSafety.Normalize(Environment.ExpandEnvironmentVariables(p.Trim().Trim('"'))); }
        catch { return ""; }
    }

    private static IEnumerable<string> SafeDirs(string dir)
    {
        try { return Directory.Exists(dir) ? Directory.GetDirectories(dir) : Array.Empty<string>(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return Array.Empty<string>(); }
    }

    /// <summary>Below a known root (never a root itself), not protected, not a link, holds no other program</summary>
    internal static bool IsDeletableFolder(string path, IReadOnlyList<string> roots, IReadOnlyCollection<string> others)
    {
        if (!roots.Any(r => PathSafety.IsSameOrUnder(path, r) && !SamePath(path, r))) return false;
        if (PathSafety.IsProtectedDirectory(path) || SafeWalker.IsReparseDirectory(path)) return false;
        var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        if (windows.Length > 0 && PathSafety.IsSameOrUnder(path, windows)) return false;
        foreach (var o in others)
        {
            var other = SafeNormalize(o);
            if (other.Length == 0) continue;
            // another program lives inside it, or it is inside another program
            if (PathSafety.IsSameOrUnder(other, path) || PathSafety.IsSameOrUnder(path, other)) return false;
        }
        return true;
    }

    /// <summary>Folders and exes of the other installed programs</summary>
    public static List<string> OtherAppPaths(IEnumerable<InstalledApp> apps, InstalledApp? except)
    {
        var list = new List<string>();
        foreach (var a in apps)
        {
            if (except is not null && a.KeyId.Equals(except.KeyId, StringComparison.OrdinalIgnoreCase)) continue;
            if (a.InstallLocation.Length > 3) list.Add(a.InstallLocation);
            var icon = a.DisplayIcon.Split(',')[0];
            if (icon.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) list.Add(icon);
            if (!a.IsMsi && a.UninstallerPath.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) list.Add(a.UninstallerPath);
        }
        var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        return list.Where(p => windows.Length == 0 || !PathSafety.IsSameOrUnder(p, windows)).ToList();
    }

    // ------------------------------------------------------------------ shortcuts

    /// <summary>Target of a .lnk file from its LinkInfo (null for advertised or network shortcuts)</summary>
    public static string? ShortcutTarget(byte[] b)
    {
        try
        {
            if (b.Length < 0x4C || BitConverter.ToUInt32(b, 0) != 0x4C) return null;
            uint flags = BitConverter.ToUInt32(b, 0x14);
            int pos = 0x4C;
            if ((flags & 0x1) != 0) pos += 2 + BitConverter.ToUInt16(b, pos); // LinkTargetIDList
            if ((flags & 0x2) == 0) return null; // no LinkInfo
            int li = pos;
            uint headerSize = BitConverter.ToUInt32(b, li + 4);
            uint liFlags = BitConverter.ToUInt32(b, li + 8);
            if ((liFlags & 0x1) == 0) return null; // no local path
            string basePath, suffix;
            if (headerSize >= 0x24)
            {
                basePath = UnicodeZ(b, li + (int)BitConverter.ToUInt32(b, li + 0x1C));
                suffix = UnicodeZ(b, li + (int)BitConverter.ToUInt32(b, li + 0x20));
            }
            else
            {
                basePath = AnsiZ(b, li + (int)BitConverter.ToUInt32(b, li + 0x10));
                suffix = AnsiZ(b, li + (int)BitConverter.ToUInt32(b, li + 0x18));
            }
            var target = basePath + suffix;
            return target.Length > 2 ? target : null;
        }
        catch (ArgumentException) { return null; }
        catch (IndexOutOfRangeException) { return null; }
    }

    private static string AnsiZ(byte[] b, int at)
    {
        int end = Array.IndexOf(b, (byte)0, at);
        return end < 0 ? "" : Encoding.Latin1.GetString(b, at, end - at);
    }

    private static string UnicodeZ(byte[] b, int at)
    {
        int end = at;
        while (end + 1 < b.Length && (b[end] != 0 || b[end + 1] != 0)) end += 2;
        return Encoding.Unicode.GetString(b, at, end - at);
    }

    private static List<Leftover> FindShortcuts(LeftoverTarget t, List<Leftover> folders, CancellationToken ct)
    {
        var result = new List<Leftover>();
        var keys = NameKeys(t.Name, t.Publisher);
        var dirs = new[]
        {
            Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory),
            Environment.GetFolderPath(Environment.SpecialFolder.Programs),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms),
        }.Where(d => d.Length > 0 && Directory.Exists(d)).ToList();
        var programsDirs = dirs.Skip(2).ToList();

        foreach (var dir in dirs)
        {
            IEnumerable<string> lnks;
            try { lnks = Directory.EnumerateFiles(dir, "*.lnk", new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 2, IgnoreInaccessible = true }).ToList(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { continue; }
            foreach (var lnk in lnks)
            {
                ct.ThrowIfCancellationRequested();
                string? target;
                try { target = ShortcutTarget(File.ReadAllBytes(lnk)); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { continue; }
                bool named = keys.Any(k => Normalize(System.IO.Path.GetFileNameWithoutExtension(lnk)).Contains(k));
                var owner = target is null ? null : folders.FirstOrDefault(f => PathSafety.IsSameOrUnder(target, f.Path));
                bool missing = target is not null && !File.Exists(target) && !Directory.Exists(target);
                if (owner is not null)
                    result.Add(new Leftover { Kind = LeftoverKind.File, Path = lnk, Confidence = owner.Confidence, Reason = "Shortcut to the program" });
                else if (missing && named)
                    result.Add(new Leftover { Kind = LeftoverKind.File, Path = lnk, Confidence = LeftoverConfidence.High, Reason = "Shortcut to a deleted program" });
            }
        }

        // Start menu folder named like the program, with nothing else in it
        foreach (var pd in programsDirs)
            foreach (var dir in SafeDirs(pd))
            {
                if (!keys.Contains(Normalize(System.IO.Path.GetFileName(dir)))) continue;
                string[] files;
                try { files = Directory.GetFiles(dir, "*", SearchOption.AllDirectories); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { continue; }
                if (files.All(f => result.Any(r => SamePath(r.Path, f)) || f.EndsWith(".url", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".ini", StringComparison.OrdinalIgnoreCase)))
                {
                    result.RemoveAll(r => PathSafety.IsSameOrUnder(r.Path, dir));
                    result.Add(new Leftover { Kind = LeftoverKind.Folder, Path = dir, Confidence = LeftoverConfidence.High, Reason = "Start menu folder of the program" });
                }
            }
        return result;
    }

    // ------------------------------------------------------------------ full scan

    /// <summary>Everything the program left behind: folders, shortcuts, registry, services, tasks</summary>
    public static async Task<List<Leftover>> ScanAsync(LeftoverTarget t, IReadOnlyCollection<string> others, Action<string>? onLine, CancellationToken ct, ScanDepth depth = ScanDepth.Fast)
    {
        onLine?.Invoke("Looking for leftover folders");
        var roots = DefaultRoots();
        var folders = await Task.Run(() => FindFolders(t, roots, others, ct), ct);
        if (depth == ScanDepth.Deep)
        {
            onLine?.Invoke("Deep scan: looking deeper for folders");
            folders.AddRange(await Task.Run(() => FindFoldersDeep(t, roots, others, folders, ct), ct));
        }
        var all = new List<Leftover>(folders);

        // traced files (shortcuts and single files)
        foreach (var item in t.Trace?.Items ?? new())
            if (item.Kind == LeftoverKind.File && File.Exists(item.Path) && !folders.Any(f => PathSafety.IsSameOrUnder(item.Path, f.Path)))
                all.Add(Traced(t, item));

        if (OperatingSystem.IsWindows())
        {
            onLine?.Invoke("Looking for shortcuts");
            all.AddRange(await Task.Run(() => FindShortcuts(t, folders, ct), ct));
            onLine?.Invoke("Looking in the registry");
            all.AddRange(await Guarded(() => FindRegistry(t, folders), "registry", ct));
            onLine?.Invoke("Looking for services and scheduled tasks");
            all.AddRange(await Guarded(() => FindServices(folders), "services", ct));
            all.AddRange(await FindTasksAsync(t, folders, ct));
            if (depth == ScanDepth.Deep)
            {
                onLine?.Invoke("Deep scan: searching the whole registry for references to the program");
                var refs = ReferencePaths(t, folders, roots.Select(r => SafeNormalize(r.Path)).Where(p => p.Length > 0).ToList(), others);
                all.AddRange(await Guarded(() => FindRegistryDeep(t, refs, ct), "deep registry", ct));
            }
        }

        var unique = all.GroupBy(l => l.Id).Select(g => g.OrderBy(l => l.Confidence).First()).ToList();
        // a key or value inside a key that is removed anyway is not listed separately
        var keyPaths = unique.Where(l => l.Kind == LeftoverKind.RegistryKey).Select(l => l.Path).ToList();
        unique.RemoveAll(l => (l.Kind == LeftoverKind.RegistryKey && keyPaths.Any(k => l.Path.StartsWith(k + "\\", StringComparison.OrdinalIgnoreCase)))
                              || (l.Kind == LeftoverKind.RegistryValue && keyPaths.Any(k => l.Path.Equals(k, StringComparison.OrdinalIgnoreCase) || l.Path.StartsWith(k + "\\", StringComparison.OrdinalIgnoreCase))));
        Log.Write($"LEFTOVERS {t.Name}: {unique.Count} found");
        return unique.OrderBy(l => l.Confidence).ThenBy(l => l.Kind).ThenBy(l => l.Path, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>One part of the scan that hits a protected place must not stop the others</summary>
    private static async Task<List<Leftover>> Guarded(Func<List<Leftover>> find, string what, CancellationToken ct)
    {
        try { return await Task.Run(find, ct); }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            Log.Write($"LEFTOVERS {what} partly skipped: {ex.Message}");
            return new List<Leftover>();
        }
    }

    private static readonly (RegistryHive Hive, string Prefix, string Software)[] SoftwareRoots =
    {
        (RegistryHive.CurrentUser, "HKCU", @"Software"),
        (RegistryHive.LocalMachine, "HKLM", @"SOFTWARE"),
        (RegistryHive.LocalMachine, "HKLM", @"SOFTWARE\WOW6432Node"),
    };

    private static RegistryKey? Open(string fullKey)
    {
        int sep = fullKey.IndexOf('\\');
        if (sep < 0) return null;
        var hive = fullKey[..sep].Equals("HKCU", StringComparison.OrdinalIgnoreCase) ? RegistryHive.CurrentUser : RegistryHive.LocalMachine;
        try { return RegistryKey.OpenBaseKey(hive, RegistryView.Registry64).OpenSubKey(fullKey[(sep + 1)..]); }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException) { return null; }
    }

    private static bool KeyExists(string fullKey) { using var k = Open(fullKey); return k is not null; }

    /// <summary>Opens a subkey for reading; keys the user may not read count as missing</summary>
    internal static RegistryKey? Sub(RegistryKey? parent, string name)
    {
        if (parent is null) return null;
        try { return parent.OpenSubKey(name); }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException or ArgumentException) { return null; }
    }

    private static List<Leftover> FindRegistry(LeftoverTarget t, List<Leftover> folders)
    {
        var result = new List<Leftover>();
        var keys = NameKeys(t.Name, t.Publisher);
        var pubKey = PublisherKey(t.Publisher);

        if (t.UninstallKey.Length > 0 && KeyExists(t.UninstallKey))
            result.Add(new Leftover { Kind = LeftoverKind.RegistryKey, Path = t.UninstallKey, Confidence = LeftoverConfidence.High, Reason = "Uninstall entry" });

        foreach (var (_, prefix, software) in SoftwareRoots)
        {
            using var sw = Open($"{prefix}\\{software}");
            if (sw is null) continue;
            foreach (var name in SafeSubKeys(sw))
            {
                if (RegistrySkip.Contains(name)) continue;
                var n = Normalize(name);
                var full = $"{prefix}\\{software}\\{name}";
                if (keys.Contains(n))
                    result.Add(new Leftover { Kind = LeftoverKind.RegistryKey, Path = full, Confidence = LeftoverConfidence.Medium, Reason = "Settings named like the program" });
                else if (pubKey.Length > 0 && n == pubKey)
                {
                    using var pk = Sub(sw, name);
                    if (pk is null) continue;
                    var subs = SafeSubKeys(pk);
                    var mine = subs.Where(s => keys.Contains(Normalize(s))).ToList();
                    if (mine.Count == 0) continue;
                    if (mine.Count == subs.Count && pk.ValueCount == 0)
                        result.Add(new Leftover { Kind = LeftoverKind.RegistryKey, Path = full, Confidence = LeftoverConfidence.Medium, Reason = "Publisher settings holding only this program" });
                    else
                        foreach (var m in mine)
                            result.Add(new Leftover { Kind = LeftoverKind.RegistryKey, Path = $"{full}\\{m}", Confidence = LeftoverConfidence.Medium, Reason = "Settings named like the program" });
                }
            }
        }

        // App Paths and Run entries pointing into the program's folders
        LeftoverConfidence? Owner(string? command)
        {
            var path = RegistryCleaner.ExtractPath(command);
            if (path is null) return null;
            return folders.FirstOrDefault(f => PathSafety.IsSameOrUnder(path, f.Path))?.Confidence;
        }
        foreach (var (prefix, appPaths) in new[] { ("HKCU", @"Software\Microsoft\Windows\CurrentVersion\App Paths"), ("HKLM", @"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths") })
        {
            using var ap = Open($"{prefix}\\{appPaths}");
            if (ap is null) continue;
            foreach (var name in SafeSubKeys(ap))
            {
                using var k = Sub(ap, name);
                if (Owner(k?.GetValue("")?.ToString()) is { } c)
                    result.Add(new Leftover { Kind = LeftoverKind.RegistryKey, Path = $"{prefix}\\{appPaths}\\{name}", Confidence = c, Reason = "App path of the program" });
            }
        }
        foreach (var run in new[] { @"HKCU\Software\Microsoft\Windows\CurrentVersion\Run", @"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Run", @"HKLM\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Run" })
        {
            using var k = Open(run);
            if (k is null) continue;
            foreach (var v in k.GetValueNames())
                if (Owner(k.GetValue(v)?.ToString()) is { } c)
                    result.Add(new Leftover { Kind = LeftoverKind.RegistryValue, Path = run, ValueName = v, Confidence = c, Reason = "Starts the program at sign-in" });
        }

        // traced keys and values
        foreach (var item in t.Trace?.Items ?? new())
        {
            if (item.Kind == LeftoverKind.RegistryKey && KeyExists(item.Path))
                result.Add(Traced(t, item));
            else if (item.Kind == LeftoverKind.RegistryValue)
            {
                using var k = Open(item.Path);
                if (k?.GetValue(item.ValueName) is not null)
                    result.Add(Traced(t, item));
            }
        }

        // a key inside another found key is removed with it
        var keyItems = result.Where(r => r.Kind == LeftoverKind.RegistryKey).ToList();
        result.RemoveAll(r => r.Kind == LeftoverKind.RegistryKey && keyItems.Any(o => o != r && r.Path.StartsWith(o.Path + "\\", StringComparison.OrdinalIgnoreCase)));
        return result;
    }

    private static List<string> SafeSubKeys(RegistryKey k)
    {
        try { return k.GetSubKeyNames().ToList(); }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException) { return new(); }
    }

    private static List<Leftover> FindServices(List<Leftover> folders)
    {
        var result = new List<Leftover>();
        using var services = Open(@"HKLM\SYSTEM\CurrentControlSet\Services");
        if (services is null || folders.Count == 0) return result;
        foreach (var name in SafeSubKeys(services))
        {
            using var k = Sub(services, name);
            var path = RegistryCleaner.ExtractPath(k?.GetValue("ImagePath")?.ToString());
            if (path is null) continue;
            var owner = folders.FirstOrDefault(f => PathSafety.IsSameOrUnder(path, f.Path));
            if (owner is not null)
                result.Add(new Leftover { Kind = LeftoverKind.Service, Path = name, Confidence = owner.Confidence, Reason = $"Service of the program ({k?.GetValue("DisplayName") ?? name})" });
        }
        return result;
    }

    private const string TasksScript = """
        $ErrorActionPreference = 'SilentlyContinue'
        $t = Get-ScheduledTask | Where-Object { $_.TaskPath -notlike '\Microsoft\*' } | ForEach-Object {
          [pscustomobject]@{ Path = $_.TaskPath; Name = $_.TaskName; Exe = [string](($_.Actions | Select-Object -First 1).Execute) }
        }
        ConvertTo-Json -InputObject @($t) -Compress
        """;

    /// <summary>Non-Microsoft scheduled tasks: (path + name, exe)</summary>
    public static async Task<List<(string Id, string Exe)>> ListTasksAsync(CancellationToken ct)
    {
        var list = new List<(string, string)>();
        if (!OperatingSystem.IsWindows()) return list;
        var (_, output, _) = await PowerShellRunner.RunAsync(TasksScript, ct);
        var json = output.Trim();
        if (json.Length == 0) return list;
        try
        {
            using var doc = JsonDocument.Parse(json);
            var items = doc.RootElement.ValueKind == JsonValueKind.Array ? doc.RootElement.EnumerateArray().ToList() : new List<JsonElement> { doc.RootElement };
            foreach (var e in items)
            {
                if (e.ValueKind != JsonValueKind.Object) continue;
                string S(string n) => e.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
                if (S("Name").Length > 0) list.Add((S("Path") + S("Name"), Environment.ExpandEnvironmentVariables(S("Exe").Trim('"'))));
            }
        }
        catch (JsonException) { }
        return list;
    }

    private static async Task<List<Leftover>> FindTasksAsync(LeftoverTarget t, List<Leftover> folders, CancellationToken ct)
    {
        var result = new List<Leftover>();
        var traced = (t.Trace?.Items ?? new()).Where(i => i.Kind == LeftoverKind.Task).Select(i => i.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (folders.Count == 0 && traced.Count == 0) return result;
        foreach (var (id, exe) in await ListTasksAsync(ct))
        {
            var owner = exe.Length == 0 ? null : folders.FirstOrDefault(f => PathSafety.IsSameOrUnder(exe, f.Path));
            if (owner is not null)
                result.Add(new Leftover { Kind = LeftoverKind.Task, Path = id, Confidence = owner.Confidence, Reason = "Scheduled task of the program" });
            else if (traced.Contains(id))
                result.Add(Traced(t, new TraceItem { Kind = LeftoverKind.Task, Path = id }));
        }
        return result;
    }

    // ------------------------------------------------------------------ removal

    public sealed class Removal
    {
        public int Removed { get; set; }
        public int Failed { get; set; }
        public long Bytes { get; set; }
        public string? RegistryBackup { get; set; }
        public List<string> Errors { get; } = new();
    }

    /// <summary>Why the user's exclusions keep the item; null = it may be removed</summary>
    public static string? WhyKept(Leftover item, PathFilter excluded) =>
        item.Kind is LeftoverKind.Folder or LeftoverKind.File ? excluded.WhyKept(item.Path, item.Kind == LeftoverKind.Folder) : null;

    /// <summary>Removes the selected leftovers: files to the Recycle Bin, registry backed up first</summary>
    /// <param name="excluded">Folders that are never deleted, whatever was selected</param>
    public static async Task<Removal> RemoveAsync(IReadOnlyList<Leftover> items, PathFilter excluded, Action<string>? onLine, CancellationToken ct, WipeMethod? secure = null)
    {
        var r = new Removal();

        // services and tasks first, so nothing holds the files
        foreach (var s in items.Where(i => i.Kind == LeftoverKind.Service))
        {
            ct.ThrowIfCancellationRequested();
            onLine?.Invoke($"Removing service {s.Path}");
            await Run("sc.exe", $"stop \"{s.Path}\"", ct);
            if (await Run("sc.exe", $"delete \"{s.Path}\"", ct) == 0) { r.Removed++; Log.Write($"LEFTOVER service {s.Path}"); }
            else { r.Failed++; r.Errors.Add($"Service {s.Path}: could not be removed (administrator rights needed)"); }
        }
        foreach (var task in items.Where(i => i.Kind == LeftoverKind.Task))
        {
            ct.ThrowIfCancellationRequested();
            int bar = task.Path.LastIndexOf('\\');
            var script = $"$ErrorActionPreference = 'Stop'\nUnregister-ScheduledTask -TaskPath {PowerShellRunner.Quote(task.Path[..(bar + 1)])} -TaskName {PowerShellRunner.Quote(task.Path[(bar + 1)..])} -Confirm:$false\n'OK'";
            var (code, output, err) = await PowerShellRunner.RunAsync(script, ct);
            if (code == 0 && output.Contains("OK")) { r.Removed++; Log.Write($"LEFTOVER task {task.Path}"); }
            else { r.Failed++; r.Errors.Add($"Task {task.Path}: {err.Trim()}"); }
        }

        // registry: backup, then delete
        var reg = items.Where(i => i.Kind is LeftoverKind.RegistryKey or LeftoverKind.RegistryValue).ToList();
        if (reg.Count > 0 && OperatingSystem.IsWindows())
        {
            onLine?.Invoke("Backing up the registry");
            var backed = RegistryCleaner.BackupKeys(reg.Select(i => i.Path), r.Errors, out var file);
            r.RegistryBackup = file;
            foreach (var item in reg)
            {
                ct.ThrowIfCancellationRequested();
                if (!backed.Contains(item.Path)) { r.Failed++; continue; }
                try
                {
                    int sep = item.Path.IndexOf('\\');
                    var hive = item.Path.StartsWith("HKCU", StringComparison.OrdinalIgnoreCase) ? RegistryHive.CurrentUser : RegistryHive.LocalMachine;
                    using var baseKey = RegistryKey.OpenBaseKey(hive, RegistryView.Registry64);
                    var path = item.Path[(sep + 1)..];
                    if (item.Kind == LeftoverKind.RegistryKey)
                    {
                        int last = path.LastIndexOf('\\');
                        using var parent = baseKey.OpenSubKey(path[..last], writable: true) ?? throw new IOException("The parent key does not exist.");
                        parent.DeleteSubKeyTree(path[(last + 1)..], throwOnMissingSubKey: false);
                    }
                    else
                    {
                        using var k = baseKey.OpenSubKey(path, writable: true) ?? throw new IOException("The key does not exist.");
                        k.DeleteValue(item.ValueName!, throwOnMissingValue: false);
                    }
                    r.Removed++;
                    Log.Write($"LEFTOVER reg {item.Path}{(item.ValueName is null ? "" : " :: " + item.ValueName)}");
                }
                catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException or ArgumentException)
                {
                    r.Failed++;
                    r.Errors.Add($"{item.Path}: {ex.Message}");
                }
            }
        }

        // files and folders to the Recycle Bin, one by one so one locked item does not stop the rest
        foreach (var f in items.Where(i => i.Kind is LeftoverKind.Folder or LeftoverKind.File))
        {
            ct.ThrowIfCancellationRequested();
            if (!File.Exists(f.Path) && !Directory.Exists(f.Path)) continue;
            if (WhyKept(f, excluded) is { } kept)
            {
                r.Failed++;
                r.Errors.Add($"{f.Path}: {kept}");
                continue;
            }
            string? error = null;
            if (secure is not null)
            {
                onLine?.Invoke($"Overwriting: {f.Path}");
                var wr = await Task.Run(() => Directory.Exists(f.Path) ? Wiper.WipeFolder(f.Path, secure, null, ct, checkSafety: false)
                    : Wiper.WipeFile(f.Path, secure, null, ct, out var we, checkSafety: false) ? new WipeResult() : new WipeResult { Failed = 1, Errors = { we ?? f.Path } }, ct);
                error = wr.Errors.FirstOrDefault();
            }
            else onLine?.Invoke($"Moving to the Recycle Bin: {f.Path}");
            if ((secure is not null || Deleter.SendToRecycleBin(new[] { f.Path }, out error)) && !File.Exists(f.Path) && !Directory.Exists(f.Path))
            {
                r.Removed++;
                r.Bytes += f.Size;
                RemoveEmptyParent(f.Path);
            }
            else
            {
                r.Failed++;
                r.Errors.Add($"{f.Path}: {error ?? "in use or access denied"}");
            }
        }
        Log.Flush();
        return r;
    }

    /// <summary>An empty publisher folder left after its only program is removed</summary>
    private static void RemoveEmptyParent(string path)
    {
        var parent = System.IO.Path.GetDirectoryName(path);
        if (parent is null) return;
        var roots = DefaultRoots().Select(x => SafeNormalize(x.Path)).ToList();
        if (!roots.Any(x => PathSafety.IsSameOrUnder(parent, x) && !SamePath(parent, x)) || PathSafety.IsProtectedDirectory(parent)) return;
        try
        {
            if (Directory.Exists(parent) && !Directory.EnumerateFileSystemEntries(parent).Any())
            {
                Directory.Delete(parent);
                Log.Write($"LEFTOVER empty {parent}");
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private static async Task<int> Run(string file, string args, CancellationToken ct)
    {
        try
        {
            var psi = new ProcessStartInfo(SystemExe.Find(file), args) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
            using var p = Process.Start(psi);
            if (p is null) return -1;
            await p.WaitForExitAsync(ct);
            return p.ExitCode;
        }
        catch (System.ComponentModel.Win32Exception) { return -1; }
    }
}
