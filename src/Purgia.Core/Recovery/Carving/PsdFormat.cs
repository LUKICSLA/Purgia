namespace Purgia.Core.Recovery;

/// <summary>Photoshop picture</summary>
internal sealed class PsdFormat : CarveFormat
{
    public override string Name => "PSD / PSB";
    public override string[] Extensions { get; } = ["psd", "psb"];

    public override bool IsHeader(ReadOnlySpan<byte> b) => b.StartsWith("8BPS"u8);

    public override CarveHit? Read(CarveReader r)
    {
        if (r.Ascii(0, 4) != "8BPS") return null;
        int version = r.U16BE(4);
        if (version is not (1 or 2)) return null;
        int channels = r.U16BE(12), depth = r.U16BE(22);
        long height = r.U32BE(14), width = r.U32BE(18);
        long maxDim = version == 1 ? 30000 : 300000;
        if (channels is < 1 or > 56 || depth is not (1 or 8 or 16 or 32) || height is < 1 || width is < 1 || height > maxDim || width > maxDim)
            return null;
        long max = Math.Min(r.Limit, MaxDocument);
        long pos = 26;
        long colorMode = r.U32BE(pos); if (colorMode < 0) return null; pos += 4 + colorMode;
        long resources = r.U32BE(pos); if (resources < 0) return null; pos += 4 + resources;
        long layers = version == 1 ? r.U32BE(pos) : r.U64BE(pos); if (layers < 0) return null; pos += (version == 1 ? 4 : 8) + layers;
        if (pos + 2 > max) return null;
        int compression = r.U16BE(pos);
        pos += 2;
        long rows = height * channels;
        if (compression == 0)
            pos += (width * depth + 7) / 8 * rows;
        else if (compression == 1)
        {
            int entry = version == 1 ? 2 : 4;
            long table = pos, sum = 0;
            for (long i = 0; i < rows; i++)
            {
                long n = entry == 2 ? r.U16BE(table + i * 2) : r.U32BE(table + i * 4);
                if (n < 0) return null;
                sum += n;
            }
            pos += rows * entry + sum;
        }
        else if (compression is 2 or 3) throw new UnknownVariantException(); // ZIP-compressed image data has no stored length
        else return null;
        return pos <= max ? new CarveHit(version == 1 ? "psd" : "psb", "Photoshop image", pos) : null;
    }
}
