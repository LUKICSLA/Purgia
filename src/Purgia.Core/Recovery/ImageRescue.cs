using Purgia.Core.Util;

namespace Purgia.Core.Recovery;

/// <summary>Copies a failing disk the gentle way: first everything readable (bad areas are skipped quickly), then the skipped areas sector by sector</summary>
public static class ImageRescue
{
    public delegate int Reader(long offset, Span<byte> buffer); // bytes read, -1 on I/O error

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

        // pass 1: fast copy, an error skips ahead (further each time) so a damaged area is not hammered
        for (long pos = 0; pos < total;)
        {
            ct.ThrowIfCancellationRequested();
            int n = (int)Math.Min(Chunk, total - pos);
            int got = read(pos, buf.AsSpan(0, n));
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
        var one = new byte[sector];
        foreach (var (start, length) in pending)
        {
            for (long s = start; s < start + length; s += sector)
            {
                ct.ThrowIfCancellationRequested();
                int len = (int)Math.Min(sector, start + length - s);
                int got = -1;
                for (int attempt = 0; attempt <= retries && got < 0; attempt++) got = read(s, one.AsSpan(0, len));
                if (got > 0)
                {
                    output.Position = s;
                    output.Write(one, 0, got);
                    continue;
                }
                progress.BadSectors++;
                if (bad.Count > 0 && bad[^1].Offset + bad[^1].Length == s) bad[^1] = (bad[^1].Offset, bad[^1].Length + len);
                else bad.Add((s, len));
            }
        }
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
