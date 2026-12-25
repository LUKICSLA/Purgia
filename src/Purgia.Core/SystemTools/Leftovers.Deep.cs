using Microsoft.Win32;
using Purgia.Core.IO;

namespace Purgia.Core.SystemTools;

/// <summary>Fast = folders, shortcuts, the program's own keys, services, tasks; Deep = also nested folders and every registry reference to the program's folders</summary>
public enum ScanDepth { Fast, Deep }

public static partial class Leftovers
{
    /// <summary>File types of Windows itself; programs add their commands to them</summary>
    private static readonly HashSet<string> SharedTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "AudioCD", "DVD", "BluRay", "Unknown", "txtfile", "inifile", "inffile", "batfile", "cmdfile", "exefile", "comfile", "regfile", "lnkfile", "piffile", "scrfile",
        "dllfile", "sysfile", "jpegfile", "pngfile", "giffile", "htmlfile", "xmlfile", "rtffile", "CompressedFolder", "InternetShortcut", "http", "https", "ftp", "mailto",
        "SystemFileAssociations", "DesktopBackground", "LibraryFolder", "Network", "Printers", "Msi.Package", "Msi.Patch",
    };

    /// <summary>The whole file type belongs to the program: everything it can do starts the program</summary>
    internal static bool OwnsFileType(string name, int ownCommands, int commands) => ownCommands == commands && !SharedTypes.Contains(name);

    /// <summary>Folders the program's files lived in, also when already deleted: (path with trailing backslash, confidence)</summary>
    public static List<(string Path, LeftoverConfidence Confidence)> ReferencePaths(LeftoverTarget t, IReadOnlyList<Leftover> folders, IReadOnlyList<string> roots, IReadOnlyCollection<string> others)
    {
        var refs = new List<(string, LeftoverConfidence)>();
        void Add(string path, LeftoverConfidence c)
        {
            var p = SafeNormalize(path);
            if (p.Length < 4) return;
            // a deleted folder is still checked the same way: below a root, not a root, holding no other program
            if (!roots.Any(r => PathSafety.IsSameOrUnder(p, r) && !SamePath(p, r))) return;
            if (PathSafety.IsProtectedDirectory(p)) return;
            if (others.Any(o => SafeNormalize(o) is { Length: > 0 } other && (PathSafety.IsSameOrUnder(other, p) || PathSafety.IsSameOrUnder(p, other)))) return;
            var withSep = p.TrimEnd('\\', '/') + "\\";
            if (!refs.Any(r => r.Item1.Equals(withSep, StringComparison.OrdinalIgnoreCase))) refs.Add((withSep, c));
        }
        foreach (var f in folders.Where(f => f.Kind == LeftoverKind.Folder)) Add(f.Path, f.Confidence);
        if (t.InstallLocation.Length > 0) Add(t.InstallLocation, LeftoverConfidence.High);
        foreach (var exe in t.Exes) if (Path.GetDirectoryName(exe) is { } d) Add(d, LeftoverConfidence.High);
        return refs;
    }

    /// <summary>The value points into one of the folders: the confidence of that folder</summary>
    public static LeftoverConfidence? References(string? value, List<(string Path, LeftoverConfidence Confidence)> refs)
    {
        if (string.IsNullOrEmpty(value) || value.Length < 4) return null;
        var v = Environment.ExpandEnvironmentVariables(value).Replace('/', '\\');
        LeftoverConfidence? best = null;
        foreach (var (path, c) in refs)
            if (v.Contains(path, StringComparison.OrdinalIgnoreCase) || v.Trim('"').TrimEnd('\\').Equals(path.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
                if (best is null || c < best) best = c;
        return best;
    }

    /// <summary>Deep folders: named like the program one level deeper, in Documents and in Temp</summary>
    private static List<Leftover> FindFoldersDeep(LeftoverTarget t, IReadOnlyList<Root> roots, IReadOnlyCollection<string> others, List<Leftover> found, CancellationToken ct)
    {
        var result = new List<Leftover>();
        var keys = NameKeys(t.Name, t.Publisher);
        var rootPaths = roots.Select(r => SafeNormalize(r.Path)).Where(p => p.Length > 0).ToList();
        void Add(string path, LeftoverConfidence c, string reason, IReadOnlyList<string> allowedRoots)
        {
            path = SafeNormalize(path);
            if (path.Length == 0 || found.Concat(result).Any(f => PathSafety.IsSameOrUnder(path, f.Path))) return;
            if (!IsDeletableFolder(path, allowedRoots, others)) return;
            result.Add(new Leftover { Kind = LeftoverKind.Folder, Path = path, Confidence = c, Reason = reason, Size = SafeWalker.MeasureTree(path, ct).Bytes });
        }
        foreach (var root in roots)
            foreach (var d1 in SafeDirs(root.Path))
                foreach (var d2 in SafeDirs(d1))
                {
                    ct.ThrowIfCancellationRequested();
                    if (keys.Contains(Normalize(Path.GetFileName(d2)))) Add(d2, LeftoverConfidence.Medium, "Named like the program, one level deeper (deep scan)", rootPaths);
                }
        var docs = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        var temp = Path.GetTempPath();
        foreach (var (root, conf, reason) in new[] { (docs, LeftoverConfidence.Medium, "In Documents, named like the program (may hold your files)"), (temp, LeftoverConfidence.High, "Temporary files of the program") })
        {
            if (root.Length == 0) continue;
            var allowed = new[] { SafeNormalize(root) };
            foreach (var d in SafeDirs(root))
                if (keys.Contains(Normalize(Path.GetFileName(d)))) Add(d, conf, reason, allowed);
        }
        return result;
    }

    // places where Windows keeps registrations that point to program files
    private static readonly (string Key, bool ValueNameIsPath, string Reason)[] PathLists =
    {
        (@"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\SharedDLLs", true, "Shared file registration"),
        (@"HKLM\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\SharedDLLs", true, "Shared file registration"),
        (@"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Installer\Folders", true, "Windows Installer folder record"),
        (@"HKCU\Software\Classes\Local Settings\Software\Microsoft\Windows\Shell\MuiCache", true, "Name cache of the program"),
        (@"HKCU\Software\Microsoft\Windows NT\CurrentVersion\AppCompatFlags\Layers", true, "Compatibility setting of the program"),
        (@"HKLM\SOFTWARE\Microsoft\Windows NT\CurrentVersion\AppCompatFlags\Layers", true, "Compatibility setting of the program"),
        (@"HKCU\Software\Microsoft\Windows NT\CurrentVersion\AppCompatFlags\Compatibility Assistant\Store", true, "Compatibility record of the program"),
        (@"HKLM\SYSTEM\CurrentControlSet\Services\SharedAccess\Parameters\FirewallPolicy\FirewallRules", false, "Firewall rule for the program"),
    };

    /// <summary>Deep registry: keys named like the program anywhere in Software, and every registration that points into its folders</summary>
    private static List<Leftover> FindRegistryDeep(LeftoverTarget t, List<(string Path, LeftoverConfidence Confidence)> refs, CancellationToken ct)
    {
        var result = new List<Leftover>();
        var keys = NameKeys(t.Name, t.Publisher);
        void Key(string path, LeftoverConfidence c, string reason) =>
            result.Add(new Leftover { Kind = LeftoverKind.RegistryKey, Path = path, Confidence = c, Reason = reason });
        void Value(string key, string name, LeftoverConfidence c, string reason) =>
            result.Add(new Leftover { Kind = LeftoverKind.RegistryValue, Path = key, ValueName = name, Confidence = c, Reason = reason });

        // 1) lists of paths kept by Windows
        foreach (var (listKey, nameIsPath, reason) in PathLists)
        {
            using var k = Open(listKey);
            if (k is null) continue;
            foreach (var v in SafeValueNames(k))
            {
                var c = nameIsPath ? References(v, refs) : References(k.GetValue(v)?.ToString(), refs);
                if (c is { } conf) Value(listKey, v, conf, reason);
            }
        }

        // 2) COM classes, type libraries, file types and application registrations in Classes
        foreach (var classes in new[] { @"HKCU\Software\Classes", @"HKLM\SOFTWARE\Classes", @"HKLM\SOFTWARE\WOW6432Node\Classes" })
        {
            ct.ThrowIfCancellationRequested();
            using var cls = Open(classes);
            if (cls is null) continue;
            using (var clsid = Sub(cls, "CLSID"))
                if (clsid is not null)
                    foreach (var id in SafeSubKeys(clsid))
                    {
                        using var c = Sub(clsid, id);
                        if (c is null) continue;
                        foreach (var server in new[] { "InprocServer32", "LocalServer32", "InprocHandler32" })
                        {
                            using var s = Sub(c, server);
                            if (References(s?.GetValue("")?.ToString(), refs) is { } conf) { Key($@"{classes}\CLSID\{id}", conf, "COM class of the program"); break; }
                        }
                    }
            using (var typelib = Sub(cls, "TypeLib"))
                if (typelib is not null)
                    foreach (var id in SafeSubKeys(typelib))
                    {
                        using var lib = Sub(typelib, id);
                        if (lib is null) continue;
                        bool hit = false;
                        foreach (var ver in SafeSubKeys(lib))
                        {
                            using var v = Sub(lib, ver);
                            if (v is null) continue;
                            foreach (var lcid in SafeSubKeys(v))
                                foreach (var plat in new[] { "win32", "win64" })
                                {
                                    using var pk = Sub(v, $@"{lcid}\{plat}");
                                    if (!hit && References(pk?.GetValue("")?.ToString(), refs) is { } conf) { Key($@"{classes}\TypeLib\{id}", conf, "Type library of the program"); hit = true; }
                                }
                        }
                    }
            var progIds = new List<string>();
            foreach (var name in SafeSubKeys(cls))
            {
                if (name.StartsWith('.') || name is "CLSID" or "TypeLib" or "Interface" or "Wow6432Node" or "WOW6432Node" or "AppID" or "Installer" or "Local Settings" or "Applications" or "*" or "Directory" or "Drive" or "Folder" or "AllFilesystemObjects") continue;
                ct.ThrowIfCancellationRequested();
                using var pk = Sub(cls, name);
                if (pk is null) continue;
                var icon = Sub(pk, "DefaultIcon");
                var hitIcon = References(icon?.GetValue("")?.ToString(), refs);
                icon?.Dispose();
                var verbs = new List<(string Name, LeftoverConfidence Confidence)>();
                int commands = 0;
                using (var shell = Sub(pk, "shell"))
                    if (shell is not null)
                        foreach (var verb in SafeSubKeys(shell))
                        {
                            using var cmd = Sub(shell, $@"{verb}\command");
                            if (cmd is null) continue;
                            commands++;
                            if (References(cmd.GetValue("")?.ToString(), refs) is { } cc) verbs.Add((verb, cc));
                        }
                bool named = keys.Contains(Normalize(name.Split('.')[0]));
                if (verbs.Count > 0 && !named && !OwnsFileType(name, verbs.Count, commands))
                {
                    // a type of Windows or of another program ("AudioCD", "txtfile") to which the program only added its command
                    foreach (var (verb, confidence) in verbs) Key($@"{classes}\{name}\shell\{verb}", confidence, "Command of the program for another file type");
                    continue;
                }
                // a file type whose command points into the program, or whose icon does and which is named like it
                if ((verbs.Count > 0 ? verbs[0].Confidence : named ? hitIcon : null) is { } hc)
                {
                    Key($@"{classes}\{name}", hc, "File type of the program");
                    progIds.Add(name);
                }
            }
            using (var apps = Sub(cls, "Applications"))
                if (apps is not null)
                    foreach (var exe in SafeSubKeys(apps))
                    {
                        using var cmd = Sub(apps, $@"{exe}\shell\open\command");
                        if (References(cmd?.GetValue("")?.ToString(), refs) is { } conf) Key($@"{classes}\Applications\{exe}", conf, "Application registration of the program");
                    }
            // file extensions offering the removed file types
            if (progIds.Count > 0)
                foreach (var ext in SafeSubKeys(cls).Where(n => n.StartsWith('.')))
                {
                    using var owp = Sub(cls, $@"{ext}\OpenWithProgids");
                    if (owp is null) continue;
                    foreach (var v in SafeValueNames(owp))
                        if (progIds.Contains(v, StringComparer.OrdinalIgnoreCase))
                            Value($@"{classes}\{ext}\OpenWithProgids", v, LeftoverConfidence.High, "Open with - the removed file type");
                }
        }

        // 3) other uninstall entries (components) installed into the program's folders
        foreach (var un in new[] { @"HKCU\Software\Microsoft\Windows\CurrentVersion\Uninstall", @"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall", @"HKLM\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall" })
        {
            using var k = Open(un);
            if (k is null) continue;
            foreach (var sub in SafeSubKeys(k))
            {
                using var e = Sub(k, sub);
                if (e is null) continue;
                var c = References(e.GetValue("InstallLocation")?.ToString(), refs) ?? References(e.GetValue("UninstallString")?.ToString(), refs);
                if (c is { } conf && !$@"{un}\{sub}".Equals(t.UninstallKey, StringComparison.OrdinalIgnoreCase))
                    Key($@"{un}\{sub}", conf, "Uninstall entry of a part of the program");
            }
        }

        // 4) the whole Software tree: keys named like the program, values pointing into its folders
        int budget = 250_000;
        foreach (var (_, prefix, software) in SoftwareRoots)
        {
            using var sw = Open($"{prefix}\\{software}");
            if (sw is null) continue;
            foreach (var top in SafeSubKeys(sw))
            {
                if (top is "Classes" or "Wow6432Node" or "WOW6432Node" or "Policies") continue;
                using var tk = Sub(sw, top);
                if (tk is not null) Walk(tk, $"{prefix}\\{software}\\{top}", 1, top.Equals("Microsoft", StringComparison.OrdinalIgnoreCase));
            }
        }

        void Walk(RegistryKey k, string path, int depth, bool microsoft)
        {
            if (--budget <= 0) return;
            ct.ThrowIfCancellationRequested();
            if (depth > 1 && IsNamedLike(path[(path.LastIndexOf('\\') + 1)..], keys, microsoft, t.Publisher))
            {
                Key(path, LeftoverConfidence.Medium, "Settings named like the program (deep scan)");
                return;
            }
            if (!microsoft)
                foreach (var v in SafeValueNames(k))
                {
                    object? data;
                    try { data = k.GetValue(v, null, RegistryValueOptions.DoNotExpandEnvironmentNames); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException) { continue; }
                    var text = data switch { string s => s, string[] arr => string.Join("\n", arr), _ => null };
                    if (References(text, refs) is { } c)
                        Value(path, v, LeftoverConfidence.Medium, c == LeftoverConfidence.High ? "Setting pointing to the removed program folder" : "Setting pointing to a folder of the program");
                }
            if (depth >= (microsoft ? 4 : 6)) return;
            foreach (var sub in SafeSubKeys(k))
            {
                using var s = Sub(k, sub);
                if (s is not null) Walk(s, $"{path}\\{sub}", depth + 1, microsoft);
            }
        }
        return result;
    }

    /// <summary>Below Software\Microsoft lie the settings of Windows: "Notepad" there is not a leftover of Notepad++</summary>
    internal static bool IsNamedLike(string key, IReadOnlyCollection<string> names, bool belowMicrosoft, string publisher) =>
        (!belowMicrosoft || Normalize(publisher).StartsWith("microsoft", StringComparison.Ordinal)) && names.Contains(Normalize(key));

    private static List<string> SafeValueNames(RegistryKey k)
    {
        try { return k.GetValueNames().ToList(); }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException) { return new(); }
    }
}
