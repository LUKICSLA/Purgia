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
}

public enum CategoryKind
{
    /// <summary>Regular file deletion by targets</summary>
    Files,
    /// <summary>Emptying the Recycle Bin via the Shell API</summary>
    RecycleBin,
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

    public static string GroupName(CleanGroup g) => g switch
    {
        CleanGroup.Windows => "Windows",
        CleanGroup.Browsers => "Browsers",
        CleanGroup.Apps => "Applications",
        CleanGroup.Graphics => "Graphics & games",
        CleanGroup.Developer => "Development",
        CleanGroup.Privacy => "Privacy",
        CleanGroup.Custom => "Custom rules",
        _ => g.ToString(),
    };
}
