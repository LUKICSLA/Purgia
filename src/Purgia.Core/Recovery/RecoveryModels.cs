namespace Purgia.Core.Recovery;

public enum RecoveryChance
{
    /// <summary>Not overwritten (or MFT-resident)</summary>
    Excellent,
    /// <summary>Partly overwritten</summary>
    Partial,
    /// <summary>All clusters are already used by another file</summary>
    Overwritten,
    /// <summary>Compressed/encrypted - cannot be recovered</summary>
    Unsupported,
}

/// <summary>Result of the structure check of a file's content</summary>
public enum IntegrityState
{
    /// <summary>Not checked yet</summary>
    NotChecked,
    /// <summary>Structure complete</summary>
    Valid,
    /// <summary>Wrong type or broken structure</summary>
    Damaged,
    /// <summary>Cannot be verified</summary>
    Unknown,
}

public sealed class DeletedFile
{
    /// <summary>MFT record, FAT cluster or -1 (deep scan)</summary>
    public long RecordNumber { get; init; }
    public required string Name { get; set; }
    public string Folder { get; set; } = "";
    public long Size { get; init; }
    public DateTime ModifiedUtc { get; init; }
    public bool IsResident { get; init; }
    /// <summary>From the deep scan - name unknown</summary>
    public bool IsCarved { get; init; }
    /// <summary>Detected type (deep scan)</summary>
    public string? Kind { get; init; }
    /// <summary>How the layout was determined</summary>
    public string? Note { get; set; }
    internal byte[]? ResidentData { get; init; }
    internal List<(long Lcn, long Length)> Runs { get; set; } = new();
    /// <summary>Number of fragments (data runs) on the disk</summary>
    public int Fragments => Runs.Count(r => r.Lcn >= 0);
    /// <summary>First data cluster, or -1</summary>
    public long FirstCluster => Runs.Count > 0 ? Runs[0].Lcn : -1;
    public RecoveryChance Chance { get; set; }
    public double OverwrittenShare { get; set; }
    public IntegrityState Integrity { get; set; }
    /// <summary>At least a part of the content is still there</summary>
    public bool CanRecover => Chance is RecoveryChance.Excellent or RecoveryChance.Partial;
    public string FullPath => Folder.Length == 0 ? Name : Folder.TrimEnd('\\') + "\\" + Name;
    public string Extension => Path.GetExtension(Name).TrimStart('.').ToLowerInvariant();
}

public sealed class RecoveryProgress
{
    public long RecordsTotal;
    public long RecordsDone;
    public long Found;
}

public sealed class DeepScanProgress
{
    public long ClustersTotal;
    public long ClustersDone;
    public long Found;

    /// <summary>What was found so far; stays here when the scan is cancelled or the drive stops responding</summary>
    public List<DeletedFile> Files { get; internal set; } = new();
}

public sealed class ImageProgress
{
    public long BytesTotal;
    public long BytesDone;
    public long BadSectors;
}
