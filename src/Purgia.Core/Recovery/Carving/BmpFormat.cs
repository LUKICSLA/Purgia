namespace Purgia.Core.Recovery;

/// <summary>BMP picture: the header says the size</summary>
internal sealed class BmpFormat : CarveFormat
{
    public override string Name => "BMP";
    public override string[] Extensions { get; } = ["bmp", "dib"];
    public override long MaxSize => MaxImage;

    public override bool IsHeader(ReadOnlySpan<byte> b) => b.StartsWith("BM"u8) && b[6] == 0 && b[7] == 0 && b[8] == 0 && b[9] == 0;

    public override CarveHit? Read(CarveReader r)
    {
        long size = r.U32LE(2), dataOffset = r.U32LE(10), dib = r.U32LE(14);
        if (size < 30 || size > MaxImage || r.U32LE(6) != 0) return null;
        if (dataOffset < 26 || dataOffset >= size) return null;
        if (dib is not (12 or 40 or 52 or 56 or 64 or 108 or 124)) return null;
        if (dib >= 40)
        {
            long w = r.U32LE(18);
            int planes = r.U16LE(26), bpp = r.U16LE(28);
            if (w <= 0 || w > 100_000 || planes != 1 || bpp is not (1 or 4 or 8 or 16 or 24 or 32)) return null;
        }
        return size <= r.Limit ? new CarveHit("bmp", "BMP image", size) : null;
    }
}
