using System.Diagnostics;

namespace Purgia.Core.Defrag;

/// <summary>Free clusters of a drive, kept while many files are moved. Only grows fuller: what is freed meanwhile shows after it is read again</summary>
public sealed class FreeSpaceMap
{
    // other programs write to the drive too; a wrong guess is harmless, Windows refuses to move data onto used clusters
    private static readonly TimeSpan MaxAge = TimeSpan.FromSeconds(30);

    private readonly Stopwatch _age = new();
    private string _drive = "";
    private byte[] _used = [];
    private long _clusters;

    internal bool IsCurrent(string drive) => _clusters > 0 && _age.Elapsed < MaxAge && string.Equals(_drive, drive, StringComparison.OrdinalIgnoreCase);

    /// <param name="used">One bit per cluster; the map keeps and changes it</param>
    internal void Set(string drive, byte[] used, long clusters)
    {
        (_drive, _used, _clusters) = (drive, used, clusters);
        _age.Restart();
    }

    /// <summary>First free place of that size, also before <paramref name="from"/> when there is none after it; -1 = none</summary>
    internal long Find(long needed, long from)
    {
        long found = Defragmenter.FindFreeRun(_used, _clusters, needed, from);
        return found < 0 && from > 0 ? Defragmenter.FindFreeRun(_used, _clusters, needed, 0) : found;
    }

    /// <summary>Marks clusters as used</summary>
    internal void Use(long start, long count)
    {
        long c = Math.Max(0, start), end = Math.Min(_clusters, start + count);
        for (; c < end && (c & 7) != 0; c++) Mark(c);
        if (end - c >= 8)
        {
            Array.Fill(_used, (byte)0xFF, (int)(c >> 3), (int)((end - c) >> 3));
            c += (end - c) & ~7L;
        }
        for (; c < end; c++) Mark(c);
    }

    private void Mark(long c) => _used[c >> 3] |= (byte)(1 << (int)(c & 7));
}
