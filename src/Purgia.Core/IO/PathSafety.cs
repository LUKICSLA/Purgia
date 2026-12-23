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

    public static bool IsSameOrUnder(string path, string parent)
    {
        return IsSameOrUnderNormalized(Normalize(path), Normalize(parent));
    }

    /// <summary>For paths that went through <see cref="Normalize"/> already</summary>
    internal static bool IsSameOrUnderNormalized(string path, string parent)
    {
        if (!path.StartsWith(parent, Cmp)) return false;
        // "C:\Users" is not above "C:\Users2"; a root ("C:\") ends with the separator itself
        return path.Length == parent.Length || parent.EndsWith(Path.DirectorySeparatorChar) || path[parent.Length] == Path.DirectorySeparatorChar;
    }

    /// <summary>Folder is protected or an ancestor of one (e.g. C:\Users)</summary>
    public static bool IsProtectedDirectory(string path)
    {
        string p;
        try { p = Normalize(path); } catch { return true; }

        var root = Path.GetPathRoot(p);
        if (string.IsNullOrEmpty(root) || string.Equals(p, root, Cmp)) return true;

        foreach (var prot in ProtectedDirs.Value)
        {
            if (string.Equals(p, prot, Cmp)) return true;
            if (IsSameOrUnderNormalized(prot, p)) return true; // p is an ancestor of a protected folder
        }
        return false;
    }

    /// <summary>Path in a system area (Windows, Program Files, ProgramData...) - tools don't delete here</summary>
    public static bool IsInSystemArea(string path)
    {
        string p;
        try { p = Normalize(path); } catch { return true; }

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
        if (IsInSystemArea(path)) { reason = "system area"; return false; }
        if (!isDirectory)
        {
            var dir = Path.GetDirectoryName(Normalize(path));
            var root = Path.GetPathRoot(path);
            if (dir is not null && string.Equals(Normalize(dir), root, Cmp) &&
                RootSystemFiles.Contains(Path.GetFileName(path), StringComparer.OrdinalIgnoreCase))
            {
                reason = "Windows system file (hiberfil.sys can be removed in Tools by turning off hibernation)";
                return false;
            }
        }
        if (isDirectory && IsProtectedDirectory(path)) { reason = "protected folder"; return false; }
        return true;
    }

    private static List<string> BuildProtectedDirs()
    {
        var list = new List<string>();
        void Add(string? p)
        {
            if (string.IsNullOrWhiteSpace(p)) return;
            try { list.Add(Normalize(p)); } catch { /* ignoruj */ }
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
            try { list.Add(Normalize(p)); } catch { }
        }
        if (!OperatingSystem.IsWindows()) return list;

        Add(Environment.GetFolderPath(Environment.SpecialFolder.Windows));
        Add(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles));
        Add(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86));
        Add(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData));
        return list;
    }
}
