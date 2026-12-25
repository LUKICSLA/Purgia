using System.Text;
using Purgia.Core.IO;

namespace Purgia.Core.SystemTools;

public static partial class Leftovers
{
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

    /// <summary>Shortcuts keep a path in the code page of Windows when it fits into it ("C:\Users\Ľubo" on a Slovak PC)</summary>
    private static readonly Lazy<Encoding> SystemCodePage = new(() =>
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        return Encoding.GetEncoding(0);
    });

    /// <summary>Surely deleted: not on a drive that is unplugged or locked, and not in a folder this user may not open</summary>
    internal static bool IsGone(string path)
    {
        try
        {
            if (OperatingSystem.IsWindows() && (System.IO.Path.GetPathRoot(path) is not { Length: > 0 } root || new DriveInfo(root) is not { DriveType: DriveType.Fixed, IsReady: true })) return false;
            File.GetAttributes(path);
            return false;
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { return true; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { return false; }
    }

    /// <summary>Target of a .lnk file from its LinkInfo (null for advertised or network shortcuts and when it cannot be read exactly)</summary>
    public static string? ShortcutTarget(byte[] b, Encoding? codePage = null)
    {
        codePage ??= SystemCodePage.Value;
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
                basePath = AnsiZ(b, li + (int)BitConverter.ToUInt32(b, li + 0x10), codePage);
                suffix = AnsiZ(b, li + (int)BitConverter.ToUInt32(b, li + 0x18), codePage);
            }
            var target = basePath + suffix;
            // "?" stands for a character the code page does not have, so the real path is not known
            return target.Length > 2 && !target.Contains('?') && !target.Contains('\uFFFD') ? target : null;
        }
        catch (ArgumentException) { return null; }
        catch (IndexOutOfRangeException) { return null; }
    }

    private static string AnsiZ(byte[] b, int at, Encoding codePage)
    {
        int end = Array.IndexOf(b, (byte)0, at);
        return end < 0 ? "" : codePage.GetString(b, at, end - at);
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
                bool missing = target is not null && IsGone(target);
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
}
