namespace Purgia.Core.Recovery;

/// <summary>JPEG photo: segments up to the end marker</summary>
internal sealed class JpegFormat : CarveFormat
{
    public override string Name => "JPEG";
    public override string[] Extensions { get; } = ["jpg", "jpeg", "jpe", "jfif"];
    public override long MaxSize => MaxImage;

    public override bool IsHeader(ReadOnlySpan<byte> b) => b[0] == 0xFF && b[1] == 0xD8 && b[2] == 0xFF;

    private static readonly byte[] Ff = { 0xFF };

    public override CarveHit? Read(CarveReader r)
    {
        int m0 = r[3];
        bool okStart = m0 is >= 0xE0 and <= 0xEF or 0xDB or 0xC0 or 0xC2 or 0xC4 or 0xFE;
        if (!okStart) return null;
        long pos = 2, max = Math.Min(r.Limit, MaxImage);
        bool sawScan = false, sawFrame = false;
        int segments = 0;
        while (pos + 2 <= max && segments++ < 100_000)
        {
            if (r[pos] != 0xFF) return null;
            int m = r[pos + 1];
            while (m == 0xFF) { pos++; m = r[pos + 1]; }
            if (m < 0) return null;
            if (m == 0xD9) return sawScan && sawFrame ? new CarveHit("jpg", "JPEG image", pos + 2) : null;
            if (m is >= 0xD0 and <= 0xD7 or 0x01) { pos += 2; continue; }
            int len = r.U16BE(pos + 2);
            if (len < 2) return null;
            if (m is >= 0xC0 and <= 0xCF and not 0xC4 and not 0xC8 and not 0xCC) sawFrame = true;
            pos += 2 + len;
            if (m != 0xDA) continue;

            // entropy-coded data until a marker other than FF00 / RSTn
            sawScan = true;
            while (pos < max)
            {
                long ff = r.IndexOf(Ff, pos, max);
                if (ff < 0) return null;
                int n = r[ff + 1];
                if (n == 0x00 || n is >= 0xD0 and <= 0xD7 || n == 0xFF) { pos = ff + (n == 0xFF ? 1 : 2); continue; }
                pos = ff;
                break;
            }
        }
        return null;
    }
}
