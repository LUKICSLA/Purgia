namespace Purgia.Core.Defrag;

public readonly record struct Extent(long Vcn, long Lcn, long Length);

public sealed class FragmentedFile
{
    public required string Path { get; init; }
    public long Size { get; init; }
    public int Fragments { get; set; }
    public List<Extent> Extents { get; set; } = new();
}

public sealed class FragmentationReport
{
    public List<FragmentedFile> Files { get; init; } = new();
    public long FilesChecked { get; init; }
    public long FragmentedFiles { get; init; }
    public long TotalFragments { get; init; }
}

/// <summary>Whole-drive defragmentation settings</summary>
public sealed class DefragOptions
{
    /// <summary>Files with fewer fragments are left alone</summary>
    public int MinFragments { get; init; } = 2;
    public long MaxFileSize { get; init; } = long.MaxValue;
    public bool ConsolidateFreeSpace { get; init; }
    /// <summary>Files over <see cref="MaxConsolidateFileSize"/> go to the end of the drive, so the start stays for files used often</summary>
    public bool MoveLargeToEnd { get; init; }
    /// <summary>Larger files stay where they are during consolidation</summary>
    public long MaxConsolidateFileSize { get; init; } = 1L << 30;

    /// <summary>Badly fragmented files up to 1 GB</summary>
    public static DefragOptions Quick => new() { MinFragments = 5, MaxFileSize = 1L << 30 };
    /// <summary>All fragmented files + free space consolidation</summary>
    public static DefragOptions Full => new() { ConsolidateFreeSpace = true };
    /// <summary>Full + large files to the end of the drive</summary>
    public static DefragOptions Layout => new() { ConsolidateFreeSpace = true, MoveLargeToEnd = true };
}

public sealed class DefragRunResult
{
    public int Candidates { get; set; }
    public int Defragmented { get; set; }
    public int Failed { get; set; }
    public long FragmentsBefore { get; set; }
    public long FragmentsAfter { get; set; }
    public int MovedForFreeSpace { get; set; }
    public int MovedToEnd { get; set; }
    /// <summary>Largest free block in clusters</summary>
    public long LargestFreeBefore { get; set; }
    public long LargestFreeAfter { get; set; }
    public int ClusterSize { get; set; }
    public List<string> Errors { get; } = new();

    /// <summary>After a cancel or an error: what was moved stays moved</summary>
    public string Until() => Candidates + MovedToEnd + MovedForFreeSpace == 0 ? "" : $"Stopped. Until then: defragmented {Defragmented:N0} of {Candidates:N0} files" +
        (MovedToEnd > 0 ? $", {MovedToEnd:N0} large files moved to the end" : "") + (MovedForFreeSpace > 0 ? $", {MovedForFreeSpace:N0} files moved to the start" : "");
}

/// <summary>Volume allocation bitmap condensed into map cells</summary>
public sealed class VolumeMap
{
    public long TotalClusters { get; init; }
    public int ClusterSize { get; init; }
    public long ClustersPerCell { get; init; }
    /// <summary>Share of allocated clusters in each cell (0 - 1)</summary>
    public double[] Used { get; init; } = Array.Empty<double>();
    public long FreeClusters { get; init; }
}
