namespace Purgia.Core.Recovery;

/// <summary>PNG picture: chunks with their checksums</summary>
internal sealed class PngFormat : CarveFormat
{
    public override string Name => "PNG";
    public override string[] Extensions { get; } = ["png"];
    public override long MaxSize => MaxImage;

    public override bool IsHeader(ReadOnlySpan<byte> b) => b[0] == 0x89 && b[1] == 'P' && b[2] == 'N' && b[3] == 'G';

    public override CarveHit? Read(CarveReader r)
    {
        if (r.U64BE(0) != unchecked((long)0x89504E470D0A1A0AUL)) return null;
        long pos = 8, max = Math.Min(r.Limit, MaxImage);
        bool first = true;
        while (pos + 12 <= max)
        {
            long len = r.U32BE(pos);
            var type = r.Ascii(pos + 4, 4);
            if (len < 0 || len > int.MaxValue || type.Length != 4 || !type.All(char.IsAsciiLetter)) return null;
            if (first && type != "IHDR") return null;
            first = false;
            // chunk CRC mismatch = foreign or damaged data
            if (r.Crc32(pos + 4, 4 + len) != r.U32BE(pos + 8 + len)) return null;
            pos += 12 + len;
            if (type == "IEND") return pos <= max ? new CarveHit("png", "PNG image", pos) : null;
        }
        return null;
    }
}
