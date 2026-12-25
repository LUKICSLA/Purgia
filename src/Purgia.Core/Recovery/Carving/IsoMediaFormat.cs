namespace Purgia.Core.Recovery;

/// <summary>ISO base media: MP4, MOV, HEIC and relatives, a row of boxes</summary>
internal sealed class IsoMediaFormat : CarveFormat
{
    public override string Name => "MP4 / MOV / M4A / HEIC / 3GP";
    public override string[] Extensions { get; } = ["mp4", "m4v", "mov", "m4a", "m4b", "3gp", "3g2", "heic", "heif", "avif"];
    public override long MaxSize => MaxMedia;

    public override bool IsHeader(ReadOnlySpan<byte> b) => b[4..].StartsWith("ftyp"u8);

    /// <summary>QuickTime from before "ftyp"</summary>
    public override CarveHit? ReadUnusual(CarveReader r) =>
        r.Ascii(4, 4) is "moov" or "mdat" or "wide" ? throw new UnknownVariantException() : null;

    private static readonly HashSet<string> TopLevelBoxes = new()
    {
        "ftyp", "moov", "mdat", "free", "skip", "wide", "uuid", "meta", "pdin", "moof", "mfra", "styp", "sidx", "pnot", "udta", "junk",
    };

    public override CarveHit? Read(CarveReader r)
    {
        long ftyp = r.U32BE(0);
        if (ftyp is < 16 or > 512 || ftyp % 4 != 0) return null;
        var brand = r.Ascii(8, 4);
        long max = Math.Min(r.Limit, MaxMedia);
        long pos = 0;
        bool moov = false, mdat = false, meta = false;
        while (pos + 8 <= max)
        {
            long size = r.U32BE(pos);
            var type = r.Ascii(pos + 4, 4);
            if (!TopLevelBoxes.Contains(type)) break;
            if (size == 1) size = r.U64BE(pos + 8);
            else if (size == 0) throw new UnknownVariantException(); // box "to the end of file" - the length is unknown
            if (size < 8 || pos + size > max) break;
            moov |= type == "moov";
            mdat |= type == "mdat";
            meta |= type == "meta";
            pos += size;
        }
        bool heif = brand is "heic" or "heix" or "mif1" or "msf1" or "hevc" or "avif";
        if (!(mdat && (moov || (heif && meta)))) return null;
        return brand switch
        {
            "qt  " => new CarveHit("mov", "QuickTime video", pos),
            "M4A " or "M4B " => new CarveHit("m4a", "M4A audio", pos),
            "avif" => new CarveHit("avif", "AVIF image", pos),
            _ when heif => new CarveHit("heic", "HEIC image", pos),
            _ when brand.StartsWith("3g") => new CarveHit("3gp", "3GP video", pos),
            _ => new CarveHit("mp4", "MP4 video", pos),
        };
    }
}
