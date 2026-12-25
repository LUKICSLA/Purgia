using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Purgia.Core.IO;

/// <summary>Protected folders and system areas</summary>
public static class PathSafety
{
    private static readonly StringComparison Cmp = StringComparison.OrdinalIgnoreCase;
    private static readonly Lazy<List<string>> ProtectedDirs = new(BuildProtectedDirs);
    private static readonly Lazy<List<string>> SystemAreas = new(BuildSystemAreas);

    public static string Normalize(string path)
    {
        var full = Path.GetFullPath(path);
        var root = Path.GetPathRoot(full);
        // keep the trailing slash for a root (e.g. "C:\"), otherwise remove it
        if (!string.IsNullOrEmpty(root) && string.Equals(full, root, Cmp)) return full;
        return Path.TrimEndingDirectorySeparator(full);
    }

    /// <summary>The usual spelling of a path, only for comparing: "\\?\C:\x", "\\localhost\C$\x" and "C:\x::$INDEX_ALLOCATION" are all "C:\x".
    /// Never open or delete the result: "C:\x." and "\\?\C:\x." can be different files</summary>
    public static string Comparable(string path)
    {
        if (!OperatingSystem.IsWindows()) return Normalize(path);
        var p = path.Replace('/', '\\');
        if (p.StartsWith(@"\\?\", StringComparison.Ordinal) || p.StartsWith(@"\\.\", StringComparison.Ordinal) || p.StartsWith(@"\??\", StringComparison.Ordinal))
        {
            var rest = p[4..];
            if (rest.StartsWith(@"UNC\", Cmp)) p = @"\\" + rest[4..];
            else if (rest.Length >= 2 && char.IsAsciiLetter(rest[0]) && rest[1] == ':' && (rest.Length == 2 || rest[2] == '\\')) p = rest.Length == 2 ? rest + '\\' : rest;
            else return DevicePrefix + rest; // a volume or device without a drive letter
        }
        // the hidden share of a whole drive ("\\server\C$"); the same folders are off limits on another PC
        if (p.StartsWith(@"\\", StringComparison.Ordinal))
        {
            int share = p.IndexOf('\\', 2) + 1;
            if (share > 3 && share + 1 < p.Length && char.IsAsciiLetter(p[share]) && p[share + 1] == '$' && (share + 2 == p.Length || p[share + 2] == '\\'))
                p = p[share] + @":\" + p[Math.Min(p.Length, share + 3)..];
        }
        int stream = p.Length > 2 ? p.IndexOf(':', 2) : -1; // "folder::$INDEX_ALLOCATION" is the folder itself
        if (stream > 0) p = p[..stream];
        return Normalize(p);
    }

    private const string DevicePrefix = @"\\?\";
    private static bool IsDevicePath(string comparable) => comparable.StartsWith(DevicePrefix, StringComparison.Ordinal);

    /// <summary>Where the item really lies when a folder above it is a link (junction, symlink, SUBST drive); null = the same place or unknown.
    /// The item itself is not followed: deleting a link removes only the link</summary>
    public static string? RealPath(string path)
    {
        if (!OperatingSystem.IsWindows()) return null;
        try
        {
            var p = Comparable(path);
            var rest = Path.GetFileName(p);
            for (var dir = Path.GetDirectoryName(p); !string.IsNullOrEmpty(dir); dir = Path.GetDirectoryName(dir))
            {
                if (FinalPath(dir) is { } real)
                {
                    var full = Normalize(Path.Combine(real, rest));
                    return string.Equals(full, p, Cmp) ? null : full;
                }
                rest = Path.Combine(Path.GetFileName(dir), rest); // does not exist (any more), the folder above may
            }
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException) { }
        return null;
    }

    /// <summary>Path of an existing folder or file with every link followed, also when it is a link itself</summary>
    public static string? FinalPath(string path)
    {
        if (!OperatingSystem.IsWindows()) return null;
        string name;
        try { name = LongName(Comparable(path)); }
        catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException) { return null; }
        using var h = CreateFile(name, 0, 7, IntPtr.Zero, 3, 0x02000000, IntPtr.Zero); // share everything, open existing, folders too
        return h.IsInvalid ? null : PathOf(h);
    }

    /// <summary>For paths longer than 260 characters</summary>
    internal static string LongName(string path) => path.StartsWith(DevicePrefix, StringComparison.Ordinal) ? path
        : path.StartsWith(@"\\", StringComparison.Ordinal) ? @"\\?\UNC\" + path[2..] : DevicePrefix + path;

    /// <summary>Opens the file itself, not what it links to</summary>
    internal static SafeFileHandle OpenToDelete(string path) =>
        CreateFile(LongName(path), 0x00010000 | 0x80 /* DELETE, read attributes */, 7, IntPtr.Zero, 3, 0x00200000 /* OPEN_REPARSE_POINT */, IntPtr.Zero);

    /// <summary>Where an opened file or folder really lies</summary>
    internal static string? PathOf(SafeFileHandle h)
    {
        var buffer = new char[512];
        uint n = GetFinalPathNameByHandle(h, buffer, (uint)buffer.Length, 0);
        if (n > buffer.Length) n = GetFinalPathNameByHandle(h, buffer = new char[n], n, 0);
        return n == 0 || n > buffer.Length ? null : Comparable(new string(buffer, 0, (int)n));
    }

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode, EntryPoint = "CreateFileW")]
    private static extern SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode, EntryPoint = "GetFinalPathNameByHandleW")]
    private static extern uint GetFinalPathNameByHandle(SafeFileHandle h, [Out] char[] path, uint size, uint flags);

    public static bool IsSameOrUnder(string path, string parent)
    {
        return IsSameOrUnderNormalized(Comparable(path), Comparable(parent));
    }

    /// <summary>For paths that went through <see cref="Normalize"/> or <see cref="Comparable"/> already</summary>
    internal static bool IsSameOrUnderNormalized(string path, string parent)
    {
        if (!path.StartsWith(parent, Cmp)) return false;
        // "C:\Users" is not above "C:\Users2"; a root ("C:\") ends with the separator itself
        return path.Length == parent.Length || parent.EndsWith(Path.DirectorySeparatorChar) || path[parent.Length] == Path.DirectorySeparatorChar;
    }

    /// <summary>Folder is protected or an ancestor of one (e.g. C:\Users), also when it is reached through a link</summary>
    public static bool IsProtectedDirectory(string path)
    {
        string p;
        try { p = Comparable(path); } catch { return true; }
        if (IsProtectedPlace(p)) return true;
        return RealPath(p) is { } real ? IsProtectedPlace(real) : IsDevicePath(p);
    }

    private static bool IsProtectedPlace(string p)
    {

        var root = Path.GetPathRoot(p);
        if (string.IsNullOrEmpty(root) || string.Equals(p, root, Cmp)) return true;

        foreach (var prot in ProtectedDirs.Value)
        {
            if (string.Equals(p, prot, Cmp)) return true;
            if (IsSameOrUnderNormalized(prot, p)) return true; // p is an ancestor of a protected folder
        }
        return false;
    }

    /// <summary>Path in a system area (Windows, Program Files, ProgramData...) - tools don't delete here.
    /// Looks only at the path, for scans; <see cref="CanUserDelete"/> also follows links above the item</summary>
    public static bool IsInSystemArea(string path)
    {
        string p;
        try { p = Comparable(path); } catch { return true; }

        foreach (var area in SystemAreas.Value)
            if (IsSameOrUnderNormalized(p, area)) return true;

        // on any drive
        var root = Path.GetPathRoot(p) ?? "";
        foreach (var name in RootSystemFolders)
            if (IsSameOrUnderNormalized(p, Path.Combine(root, name))) return true;

        return false;
    }

    private static readonly string[] RootSystemFolders =
        { "$Recycle.Bin", "System Volume Information", "$WinREAgent", "Recovery", "$SysReset", "$Windows.~BT", "$Windows.~WS" };

    private static readonly string[] RootSystemFiles =
        { "pagefile.sys", "hiberfil.sys", "swapfile.sys", "DumpStack.log", "DumpStack.log.tmp", "bootmgr", "BOOTNXT" };

    /// <summary>May a tool delete this?</summary>
    public static bool CanUserDelete(string path, bool isDirectory, out string? reason)
    {
        reason = null;
        if (!Path.IsPathFullyQualified(path)) { reason = "not a full path"; return false; } // would depend on the current folder
        string p;
        try { p = Comparable(path); } catch { reason = "the path is not valid"; return false; }
        var real = RealPath(p);
        if (real is null && IsDevicePath(p)) { reason = "a device path that cannot be checked"; return false; }
        if (IsInSystemArea(p) || real is not null && IsInSystemArea(real)) { reason = "system area"; return false; }
        if (!isDirectory)
        {
            static bool IsRootSystemFile(string f) => string.Equals(Path.GetDirectoryName(f), Path.GetPathRoot(f), Cmp)
                && RootSystemFiles.Contains(Path.GetFileName(f), StringComparer.OrdinalIgnoreCase);
            if (IsRootSystemFile(p) || real is not null && IsRootSystemFile(real))
            {
                reason = "Windows system file (hiberfil.sys can be removed in Tools by turning off hibernation)";
                return false;
            }
        }
        if (IsProtectedPlace(p) || real is not null && IsProtectedPlace(real)) { reason = "protected folder"; return false; }
        return true;
    }

    /// <summary>A known folder can be a link to another drive itself; both places are protected</summary>
    private static void AddWithTarget(List<string> list, string folder)
    {
        try
        {
            var p = Comparable(folder);
            list.Add(p);
            if (FinalPath(p) is { } target && !string.Equals(target, p, Cmp)) list.Add(target);
        }
        catch { /* not a usable path */ }
    }

    private static List<string> BuildProtectedDirs()
    {
        var list = new List<string>();
        void Add(string? p)
        {
            if (string.IsNullOrWhiteSpace(p)) return;
            AddWithTarget(list, p);
        }

        foreach (Environment.SpecialFolder sf in new[]
        {
            Environment.SpecialFolder.Windows,
            Environment.SpecialFolder.System,
            Environment.SpecialFolder.SystemX86,
            Environment.SpecialFolder.ProgramFiles,
            Environment.SpecialFolder.ProgramFilesX86,
            Environment.SpecialFolder.CommonApplicationData,
            Environment.SpecialFolder.UserProfile,
            Environment.SpecialFolder.Desktop,
            Environment.SpecialFolder.DesktopDirectory,
            Environment.SpecialFolder.MyDocuments,
            Environment.SpecialFolder.MyPictures,
            Environment.SpecialFolder.MyMusic,
            Environment.SpecialFolder.MyVideos,
            Environment.SpecialFolder.ApplicationData,
            Environment.SpecialFolder.LocalApplicationData,
            Environment.SpecialFolder.CommonDesktopDirectory,
            Environment.SpecialFolder.CommonDocuments,
            Environment.SpecialFolder.StartMenu,
            Environment.SpecialFolder.Startup,
            Environment.SpecialFolder.Fonts,
        })
        {
            Add(Environment.GetFolderPath(sf));
        }

        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (!string.IsNullOrEmpty(profile))
        {
            Add(Path.Combine(profile, "Downloads"));
            Add(Path.Combine(profile, "AppData"));
            Add(Path.Combine(profile, "AppData", "LocalLow"));
            Add(Path.Combine(profile, "OneDrive"));
            Add(Path.GetDirectoryName(profile)); // C:\Users
        }

        Add(Path.GetTempPath());
        return list;
    }

    private static List<string> BuildSystemAreas()
    {
        var list = new List<string>();
        void Add(string? p)
        {
            if (string.IsNullOrWhiteSpace(p)) return;
            AddWithTarget(list, p);
        }
        if (!OperatingSystem.IsWindows()) return list;

        Add(Environment.GetFolderPath(Environment.SpecialFolder.Windows));
        Add(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles));
        Add(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86));
        Add(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData));
        return list;
    }
}
