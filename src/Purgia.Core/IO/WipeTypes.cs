namespace Purgia.Core.IO;

/// <summary>Live progress of an erase (read from the UI thread)</summary>
public sealed class WipeProgress
{
    private long _done;
    public long Done => Interlocked.Read(ref _done);
    public long Total { get; set; }
    public int Pass { get; set; }
    public int Passes { get; set; }
    public string Current { get; set; } = "";
    public bool Verifying { get; set; }
    public void Add(long bytes) => Interlocked.Add(ref _done, bytes);
    public double? Share => Total > 0 ? Math.Min(1, (double)Done / Total) : null;
}

public sealed class WipeResult
{
    public int Files { get; set; }
    public int Failed { get; set; }
    public long Bytes { get; set; }
    public bool VerifyFailed { get; set; }
    public List<string> Errors { get; } = new();
    /// <summary>Files whose content stays on the drive under another name (hard link)</summary>
    public int KeptElsewhere => Shared.Count;
    internal HashSet<(uint, ulong)> Shared { get; init; } = new();
    /// <summary>Files Windows kept compressed: they are unpacked to a new place before they can be overwritten, the old data may stay in the free space</summary>
    public int WereCompressed { get; set; }
    /// <summary>Only deleted: files stored just in the cloud, or whose content Windows keeps somewhere else</summary>
    public int NotOverwritten { get; set; }
    /// <summary>The file that was being erased when it was cancelled; part of it may be overwritten already</summary>
    public string? Interrupted { get; set; }
    /// <summary>Free space: bytes the passes did not reach</summary>
    public long NotReached { get; set; }
}
