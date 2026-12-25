namespace Purgia.Core.Recovery;

/// <summary>What a recovered file lacks</summary>
/// <param name="AtEnd">Bytes missing at the end, because the disk no longer knows where they were</param>
/// <param name="Unreadable">Bytes the disk could not read; the file has zeros there</param>
public readonly record struct MissingContent(long AtEnd, long Unreadable)
{
    public bool Any => AtEnd > 0 || Unreadable > 0;
}

/// <summary>Reads around the places a failing disk cannot read, so that one bad sector does not cost the whole file</summary>
internal sealed class PatientReader(Func<long, int, byte[]> read)
{
    private const int Smallest = 4096, Coarse = 65536;
    /// <summary>After so many failures in a row the area is dead: smaller steps would only take hours</summary>
    private const int DeadRun = 32;
    private int _failedInRow;

    /// <summary>Bytes given as zeros so far</summary>
    public long Unreadable { get; private set; }

    /// <summary>Shorter than <paramref name="count"/> only where the source ends</summary>
    public byte[] Read(long offset, int count, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        try
        {
            var data = read(offset, count);
            _failedInRow = 0;
            return data;
        }
        catch (IOException ex) when (IsBadPlace(ex)) { _failedInRow++; }
        if (count <= (_failedInRow > DeadRun ? Coarse : Smallest))
        {
            Unreadable += count;
            return new byte[count];
        }
        int half = (count / 2 + Smallest - 1) / Smallest * Smallest;
        var first = Read(offset, half, ct);
        return first.Length < half ? first : [.. first, .. Read(offset + half, count - half, ct)];
    }

    /// <summary>The disk answers, only this place is damaged. When the disk is gone, nothing more can be read and the error goes on</summary>
    public static bool IsBadPlace(IOException ex) =>
        (ex.HResult & 0xFFFF0000) == 0x80070000 && (ex.HResult & 0xFFFF) is 23 /* CRC */ or 27 /* sector not found */ or 30 /* read fault */ or 483 /* hardware error */ or 1117 /* I/O device */;
}
