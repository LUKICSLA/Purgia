namespace Purgia.Core.Cleaning;

public enum CleanGroup
{
    Windows,
    Browsers,
    Apps,
    Graphics,
    Developer,
    Privacy,
    Custom,
    /// <summary>Found by the deep scan of the whole PC (not in the catalog)</summary>
    Deep,
}

public enum CategoryKind
{
    /// <summary>Regular file deletion by targets</summary>
    Files,
    /// <summary>Emptying the Recycle Bin via the Shell API</summary>
    RecycleBin,
    /// <summary>A fixed list of files found by the deep scan; only these files can ever be deleted</summary>
    Discovered,
}

/// <summary>One cleanup target: folder + mask</summary>
public sealed class CleanTarget
{
    public required string Directory { get; init; }
    public string Pattern { get; init; } = "*";
    public bool Recursive { get; init; } = true;

    /// <summary>Remove empty subfolders afterwards (target kept)</summary>
    public bool RemoveEmptyDirs { get; init; } = true;

    public override string ToString() => Pattern == "*" ? Directory : System.IO.Path.Combine(Directory, Pattern);
}

/// <summary>Cleanup category (e.g. "Google Chrome cache")</summary>
public sealed class CleanCategory
{
    public required string Id { get; init; }
    public required CleanGroup Group { get; init; }
    public required string Name { get; init; }
    public string Description { get; init; } = "";
    public List<CleanTarget> Targets { get; init; } = new();
    public CategoryKind Kind { get; init; } = CategoryKind.Files;

    /// <summary>Enabled on first launch</summary>
    public bool DefaultEnabled { get; init; } = true;

    /// <summary>Needs admin for a full cleanup</summary>
    public bool RequiresAdmin { get; init; }

    /// <summary>Warning shown with the category</summary>
    public string? Warning { get; init; }

    /// <summary>Processes that lock the files</summary>
    public string[] ProcessNames { get; init; } = Array.Empty<string>();

    /// <summary>Apply the temp-file age filter</summary>
    public bool UseAgeFilter { get; init; }

    /// <summary>Own minimum age; overrides the temp-file age</summary>
    public int? MinAgeHours { get; init; }

    /// <summary>Files found by the deep scan (<see cref="CategoryKind.Discovered"/>)</summary>
    public IReadOnlyList<IO.FsEntry> Discovered { get; init; } = Array.Empty<IO.FsEntry>();

    /// <summary>Where the files were searched (shown instead of targets for discovered categories)</summary>
    public IReadOnlyList<string> Roots { get; init; } = Array.Empty<string>();

    private HashSet<string>? _discoveredPaths;

    /// <summary>Was this exact file found by the deep scan?</summary>
    public bool WasDiscovered(string path)
    {
        var set = _discoveredPaths ??= new HashSet<string>(Discovered.Select(d => d.Path), StringComparer.OrdinalIgnoreCase);
        return set.Contains(path);
    }

    public static string GroupName(CleanGroup g) => g switch
    {
        CleanGroup.Windows => "Windows",
        CleanGroup.Browsers => "Browsers",
        CleanGroup.Apps => "Applications",
        CleanGroup.Graphics => "Graphics & games",
        CleanGroup.Developer => "Development",
        CleanGroup.Privacy => "Privacy",
        CleanGroup.Custom => "Custom rules",
        CleanGroup.Deep => "Deep scan – found on this PC",
        _ => g.ToString(),
    };
}
