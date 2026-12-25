using Microsoft.Win32;

namespace Purgia.Core.Cleaning;

/// <summary>Base paths for the rules (replaceable in tests)</summary>
public sealed record KnownPaths(
    string Local,
    string Roaming,
    string LocalLow,
    string UserProfile,
    string Windows,
    string ProgramData,
    string Temp,
    string SystemDrive,
    string? SteamPath)
{
    public static KnownPaths FromEnvironment()
    {
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        var sysDrive = Path.GetPathRoot(string.IsNullOrEmpty(windows) ? profile : windows) ?? "C:\\";
        return new KnownPaths(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            Path.Combine(profile, "AppData", "LocalLow"),
            profile,
            windows,
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            Path.TrimEndingDirectorySeparator(Path.GetTempPath()),
            sysDrive,
            FindSteam());
    }

    private static string? FindSteam()
    {
        if (!OperatingSystem.IsWindows()) return null;
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam");
            var p = key?.GetValue("SteamPath") as string;
            if (!string.IsNullOrWhiteSpace(p))
                return Path.GetFullPath(p.Replace('/', Path.DirectorySeparatorChar));
        }
        catch { }
        return null;
    }
}

/// <summary>All cleanup categories that exist on this PC</summary>
public static partial class CategoryCatalog
{
    public static List<CleanCategory> Build() => Build(KnownPaths.FromEnvironment());

    /// <summary>Built-in categories + valid custom rules</summary>
    public static List<CleanCategory> Build(IEnumerable<CustomCleanRule>? custom)
    {
        var all = Build();
        if (custom is not null)
            all.AddRange(custom.Where(r => CustomRules.Validate(r) is null).Select(CustomRules.ToCategory));
        return all;
    }

    public static List<CleanCategory> Build(KnownPaths k)
    {
        var b = new Builder(k);
        b.Windows();
        b.Browsers();
        b.Applications();
        b.Graphics();
        b.Development();
        b.Privacy();
        return b.Result();
    }

    /// <summary>Collects the categories; every group has its method</summary>
    private sealed partial class Builder(KnownPaths k)
    {
        private readonly List<CleanCategory> _all = new();

        // paths in the known folders
        private string L(params string[] p) => Path.Combine(new[] { k.Local }.Concat(p).ToArray());
        private string R(params string[] p) => Path.Combine(new[] { k.Roaming }.Concat(p).ToArray());
        private string LL(params string[] p) => Path.Combine(new[] { k.LocalLow }.Concat(p).ToArray());
        private string U(params string[] p) => Path.Combine(new[] { k.UserProfile }.Concat(p).ToArray());
        private string W(params string[] p) => Path.Combine(new[] { k.Windows }.Concat(p).ToArray());
        private string PD(params string[] p) => Path.Combine(new[] { k.ProgramData }.Concat(p).ToArray());

        private static CleanTarget T(string dir, string pattern = "*", bool recursive = true, bool removeEmpty = true) =>
            new() { Directory = dir, Pattern = pattern, Recursive = recursive, RemoveEmptyDirs = removeEmpty };

        /// <summary>Without the categories that have nothing on this PC</summary>
        public List<CleanCategory> Result() => _all.Where(c => c.Kind != CategoryKind.Files || c.Targets.Any(t => Directory.Exists(t.Directory))).ToList();
    }

    private static List<string> SafeDirs(string path)
    {
        try { return Directory.Exists(path) ? Directory.EnumerateDirectories(path).ToList() : new List<string>(); }
        catch { return new List<string>(); }
    }
}
