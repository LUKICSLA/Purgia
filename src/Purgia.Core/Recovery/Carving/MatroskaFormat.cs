using System.Text;

namespace Purgia.Core.Recovery;

/// <summary>Matroska and WebM video</summary>
internal sealed class MatroskaFormat : CarveFormat
{
    public override string Name => "MKV / WebM";
    public override string[] Extensions { get; } = ["mkv", "webm", "mka"];
    public override long MaxSize => MaxMedia;

    public override bool IsHeader(ReadOnlySpan<byte> b) => b[0] == 0x1A && b[1] == 0x45 && b[2] == 0xDF && b[3] == 0xA3;

    private static (long Value, int Len) Vint(CarveReader r, long pos, bool keepMarker)
    {
        int first = r[pos];
        if (first <= 0) return (-1, 0);
        int len = 1;
        while (len <= 8 && (first & (0x80 >> (len - 1))) == 0) len++;
        if (len > 8) return (-1, 0);
        long v = keepMarker ? first : first & (0xFF >> len);
        bool allOnes = (first & (0xFF >> len)) == (0xFF >> len);
        for (int i = 1; i < len; i++)
        {
            int b = r[pos + i];
            if (b < 0) return (-1, 0);
            allOnes &= b == 0xFF;
            v = (v << 8) | (uint)b;
        }
        if (!keepMarker && allOnes) return (long.MaxValue, len); // unknown size
        return (v, len);
    }

    public override CarveHit? Read(CarveReader r)
    {
        if (r.U32BE(0) != 0x1A45DFA3) return null;
        var (hsize, hl) = Vint(r, 4, false);
        if (hsize is <= 0 or > 4096) return null;
        long pos = 4 + hl + hsize;
        var header = Encoding.ASCII.GetString(r.ReadBytes(4 + hl, (int)hsize));
        var (id, il) = Vint(r, pos, true);
        if (id != 0x18538067) return null; // Segment
        var (size, sl) = Vint(r, pos + il, false);
        if (size == long.MaxValue) throw new UnknownVariantException(); // recorded live, the size was never filled in
        if (size <= 0) return null;
        long total = pos + il + sl + size;
        if (total > Math.Min(r.Limit, MaxMedia)) return null;
        return header.Contains("webm")
            ? new CarveHit("webm", "WebM video", total)
            : new CarveHit("mkv", "Matroska video", total);
    }
}
