using Purgia.Core.Util;

namespace Purgia.Core.Recovery;

/// <summary>Copies a failing disk the gentle way: first everything readable (bad areas are skipped quickly), then the skipped areas sector by sector</summary>
public static class ImageRescue
{
    public delegate int Reader(long offset, Span<byte> buffer); // bytes read, Unreadable or Gone
    public const int Unreadable = -1, Gone = -2; // Gone = the drive does not answer at all
    private const int GoneLimit = 5;             // so many times in a row: it is not coming back
    private const int Block = 64 << 10;
    private const int DeadRun = 16;              // after so many bad sectors in a row the next ones get one attempt

    private const int Chunk = 4 << 20;
    private const long MaxSkip = 64L << 20;

    /// <summary>Writes <paramref name="total"/> bytes to <paramref name="output"/>; returns unreadable ranges (filled with zeros)</summary>
    public static List<(long Offset, long Length)> Copy(Reader read, long total, int sector, Stream output, ImageProgress progress, CancellationToken ct,
        int retries = 2)
    {
        progress.BytesTotal = total;
        progress.BytesDone = 0;
        progress.BadSectors = 0;
        var pending = new List<(long Offset, long Length)>();
        var buf = new byte[Chunk];
        var zeros = new byte[Chunk];
        long skip = Chunk, lastLog = 0;
        int gone = 0;
        int Read(long offset, Span<byte> dst)
        {
            int got = read(offset, dst);
            gone = got == Gone ? gone + 1 : 0;
            return got;
        }

        // pass 1: fast copy, an error skips ahead (further each time) so a damaged area is not hammered
        for (long pos = 0; pos < total;)
        {
            ct.ThrowIfCancellationRequested();
            int n = (int)Math.Min(Chunk, total - pos);
            if (gone >= GoneLimit)
            {
                pending.Add((pos, total - pos));
                break;
            }
            int got = Read(pos, buf.AsSpan(0, n));
            output.Position = pos;
            if (got >= 0)
            {
                output.Write(buf, 0, got);
                if (got < n) output.Write(zeros, 0, n - got);
                pos += n;
                skip = Chunk;
            }
            else
            {
                long len = Math.Min(Math.Max(skip, n), total - pos);
                pending.Add((pos, len));
                for (long z = 0; z < len; z += Chunk) output.Write(zeros, 0, (int)Math.Min(Chunk, len - z));
                pos += len;
                skip = Math.Min(skip * 2, MaxSkip);
            }
            progress.BytesDone = pos;
            if (pos - lastLog >= total / 50 + 1)
            {
                lastLog = pos;
                LiveLog.Scan($"Drive image: {(double)pos / total:P0}" + (pending.Count > 0 ? $" · {pending.Count:N0} areas to retry" : ""));
            }
        }

        // pass 2: the skipped areas sector by sector, each bad sector tried again
        var bad = new List<(long Offset, long Length)>();
        if (pending.Count > 0) LiveLog.Info($"Retrying {pending.Count:N0} unreadable areas ({ByteSize.Format(pending.Sum(p => p.Length))}) sector by sector");
        int row = 0; // bad sectors in a row
        void Bad(long offset, long length)
        {
            progress.BadSectors += (length + sector - 1) / sector;
            if (bad.Count > 0 && bad[^1].Offset + bad[^1].Length == offset) bad[^1] = (bad[^1].Offset, bad[^1].Length + length);
            else bad.Add((offset, length));
        }
        foreach (var (start, length) in pending)
        {
            long blockEnd = start; // up to here sector by sector
            for (long s = start; s < start + length;)
            {
                ct.ThrowIfCancellationRequested();
                if (gone >= GoneLimit)
                {
                    Bad(s, start + length - s); // what was copied before stays usable
                    break;
                }
                int len = (int)Math.Min(Block, start + length - s), got;
                if (s >= blockEnd)
                {
                    // most of a skipped area is usually fine
                    got = Read(s, buf.AsSpan(0, len));
                    if (got == len)
                    {
                        output.Position = s;
                        output.Write(buf, 0, got);
                        s += len;
                        row = 0;
                        continue;
                    }
                    blockEnd = s + len;
                }
                len = (int)Math.Min(sector, start + length - s);
                got = Unreadable;
                int attempts = row >= DeadRun ? 1 : retries + 1;
                for (int attempt = 0; attempt < attempts && got < 0 && gone < GoneLimit; attempt++) got = Read(s, buf.AsSpan(0, len));
                if (got > 0)
                {
                    output.Position = s;
                    output.Write(buf, 0, got);
                    row = 0;
                }
                else
                {
                    row++;
                    Bad(s, len);
                }
                s += len;
            }
        }
        if (gone >= GoneLimit) LiveLog.Warn("The drive stopped responding – the rest of the image is empty. Connect it again and make a new image to get more.");
        output.SetLength(total);
        return bad;
    }

    /// <summary>Text map of the unreadable ranges next to the image</summary>
    public static void WriteMap(string imagePath, IReadOnlyList<(long Offset, long Length)> bad, int sector)
    {
        var lines = new List<string> { "# Purgia drive image - unreadable areas (filled with zeros)", "# offset_bytes  length_bytes  first_sector" };
        lines.AddRange(bad.Select(b => $"{b.Offset}  {b.Length}  {b.Offset / sector}"));
        File.WriteAllLines(imagePath + ".badsectors.txt", lines);
    }
}
