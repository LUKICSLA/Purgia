namespace Purgia.Core.IO;

/// <summary>Set of folders prepared once for many checks (exclusions, category targets); same answers as <see cref="PathSafety.IsSameOrUnder"/></summary>
public sealed class PathFilter
{
    private readonly List<string> _folders = new();

    /// <summary>Empty and invalid paths are ignored</summary>
    public PathFilter(IEnumerable<string> folders)
    {
        foreach (var f in folders)
        {
            if (string.IsNullOrWhiteSpace(f)) continue;
            try { _folders.Add(PathSafety.Normalize(f)); } catch { }
        }
    }

    public bool IsEmpty => _folders.Count == 0;

    /// <summary>The path is one of the folders or lies inside one</summary>
    public bool Contains(string path)
    {
        if (_folders.Count == 0) return false;
        string p;
        try { p = PathSafety.Normalize(path); } catch { return false; }
        foreach (var f in _folders)
            if (PathSafety.IsSameOrUnderNormalized(p, f)) return true;
        return false;
    }

    /// <summary>One of the folders lies inside the path (deleting the path would take it along)</summary>
    public bool HasInside(string path)
    {
        if (_folders.Count == 0) return false;
        string p;
        try { p = PathSafety.Normalize(path); } catch { return false; }
        foreach (var f in _folders)
            if (PathSafety.IsSameOrUnderNormalized(f, p)) return true;
        return false;
    }

    /// <summary>Why an item chosen in a tool may not be deleted because of the exclusions; null = it may</summary>
    public string? WhyKept(string path, bool isDirectory) =>
        Contains(path) ? "excluded in Settings"
        : isDirectory && HasInside(path) ? "contains a folder excluded in Settings"
        : null;
}
