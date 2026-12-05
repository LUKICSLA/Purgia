namespace Purgia.Core.IO;

/// <summary>Traversal settings; 1 thread and skipped virtual folders by default (bindflt.sys BSOD on Windows 11)</summary>
public static class ScanTuning
{
    private static volatile int _maxThreads = 1;
    private static volatile HashSet<string> _skip = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Max threads for file-system work (1 = sequential)</summary>
    public static int MaxThreads
    {
        get => _maxThreads;
        set => _maxThreads = Math.Clamp(value, 1, 16);
    }

    public static ParallelOptions Parallel(CancellationToken ct) =>
        new() { CancellationToken = ct, MaxDegreeOfParallelism = MaxThreads };

    /// <summary>Folders that are never entered (normalized paths)</summary>
    public static IReadOnlyCollection<string> SkippedDirectories => _skip;

    public static void SetSkippedDirectories(IEnumerable<string> dirs)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var d in dirs)
        {
            if (string.IsNullOrWhiteSpace(d)) continue;
            try { set.Add(PathSafety.Normalize(d)); } catch { }
        }
        _skip = set;
    }

    public static bool IsSkipped(string directory)
    {
        var s = _skip;
        if (s.Count == 0) return false;
        try { return s.Contains(Path.TrimEndingDirectorySeparator(directory)); }
        catch { return false; }
    }

    /// <summary>Existing virtualized folders (bind links / containers)</summary>
    public static List<string> DefaultVirtualizedDirectories()
    {
        var list = new List<string>();
        if (!OperatingSystem.IsWindows()) return list;

        var pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        var pd = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
        var win = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        foreach (var p in new[]
                 {
                     Path.Combine(pf, "WindowsApps"),                          // Store apps (MSIX)
                     Path.Combine(pd, "Microsoft", "Windows", "Containers"),   // Windows Sandbox / kontajnery
                     Path.Combine(pd, "Docker"),
                     Path.Combine(pd, "Microsoft", "Windows", "AppRepository"),
                     Path.Combine(win, "SystemApps"),
                     Path.Combine(win, "Containers"),
                 })
        {
            try { if (Directory.Exists(p)) list.Add(PathSafety.Normalize(p)); } catch { }
        }
        return list;
    }
}
