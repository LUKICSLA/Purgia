namespace Purgia.Core.Recovery;

/// <summary>GIF picture: blocks up to the trailer</summary>
internal sealed class GifFormat : CarveFormat
{
    public override string Name => "GIF";
    public override string[] Extensions { get; } = ["gif"];
    public override long MaxSize => MaxImage;

    public override bool IsHeader(ReadOnlySpan<byte> b) => b.StartsWith("GIF8"u8);

    public override CarveHit? Read(CarveReader r)
    {
        var sig = r.Ascii(0, 6);
        if (sig != "GIF87a" && sig != "GIF89a") return null;
        long max = Math.Min(r.Limit, MaxImage);
        int flags = r[10];
        long pos = 13 + ((flags & 0x80) != 0 ? 3 * (1 << ((flags & 7) + 1)) : 0);
        bool image = false;
        while (pos < max)
        {
            int b = r[pos];
            if (b == 0x3B) return image ? new CarveHit("gif", "GIF image", pos + 1) : null;
            if (b == 0x21) { pos += 2; }
            else if (b == 0x2C)
            {
                int lf = r[pos + 9];
                pos += 10 + ((lf & 0x80) != 0 ? 3 * (1 << ((lf & 7) + 1)) : 0) + 1;
                image = true;
            }
            else return null;
            // sub-blocks
            while (pos < max)
            {
                int n = r[pos];
                if (n < 0) return null;
                pos += 1 + n;
                if (n == 0) break;
            }
        }
        return null;
    }
}
