namespace Purgia.Core.Recovery;

/// <summary>MP3 audio: a tag and frames of one stream</summary>
internal sealed class Mp3Format : CarveFormat
{
    public override string Name => "MP3";
    public override string[] Extensions { get; } = ["mp3"];
    public override long MaxSize => MaxMedia;

    public override bool IsHeader(ReadOnlySpan<byte> b) => b.StartsWith("ID3"u8) && b[3] is >= 2 and <= 4;

    /// <summary>Without a tag it is too vague for a search, but not for a file called .mp3</summary>
    public override CarveHit? ReadUnusual(CarveReader r) => r[0] == 0xFF ? Frames(r, 0) : null;

    private static readonly int[][] Bitrates =
    {
        new[] { 0, 32, 64, 96, 128, 160, 192, 224, 256, 288, 320, 352, 384, 416, 448 }, // MPEG1 L1
        new[] { 0, 32, 48, 56, 64, 80, 96, 112, 128, 160, 192, 224, 256, 320, 384 },    // MPEG1 L2
        new[] { 0, 32, 40, 48, 56, 64, 80, 96, 112, 128, 160, 192, 224, 256, 320 },     // MPEG1 L3
        new[] { 0, 32, 48, 56, 64, 80, 96, 112, 128, 144, 160, 176, 192, 224, 256 },    // MPEG2 L1
        new[] { 0, 8, 16, 24, 32, 40, 48, 56, 64, 80, 96, 112, 128, 144, 160 },         // MPEG2 L2 / L3
    };

    private static readonly int[][] Rates =
    {
        new[] { 11025, 12000, 8000 },  // MPEG2.5
        Array.Empty<int>(),
        new[] { 22050, 24000, 16000 }, // MPEG2
        new[] { 44100, 48000, 32000 }, // MPEG1
    };

    /// <summary>MPEG audio frame length, key = version/layer/rate (frames of one stream share it), or 0</summary>
    private static (int Length, int Key) Frame(CarveReader r, long pos)
    {
        int b0 = r[pos], b1 = r[pos + 1], b2 = r[pos + 2];
        if (b0 != 0xFF || b1 < 0 || (b1 & 0xE0) != 0xE0 || b2 < 0) return (0, 0);
        int version = (b1 >> 3) & 3, layer = (b1 >> 1) & 3;
        int bitrateIdx = b2 >> 4, rateIdx = (b2 >> 2) & 3, pad = (b2 >> 1) & 1;
        if (version == 1 || layer == 0 || bitrateIdx is 0 or 15 || rateIdx == 3) return (0, 0);
        int rate = Rates[version][rateIdx];
        bool mpeg1 = version == 3;
        int table = mpeg1 ? 3 - layer : layer == 3 ? 3 : 4; // layer bits: 3 = L1, 2 = L2, 1 = L3
        int bitrate = Bitrates[table][bitrateIdx] * 1000;
        int len = layer == 3
            ? (12 * bitrate / rate + pad) * 4
            : (layer == 1 && !mpeg1 ? 72 : 144) * bitrate / rate + pad;
        return (len, (version << 4) | (layer << 2) | rateIdx);
    }

    public override CarveHit? Read(CarveReader r)
    {
        if (r.Ascii(0, 3) != "ID3" || r[3] is < 2 or > 4) return null;
        int flags = r[5];
        long size = 0;
        for (int i = 6; i < 10; i++)
        {
            int b = r[i];
            if (b is < 0 or >= 0x80) return null; // syncsafe integer
            size = (size << 7) | (uint)b;
        }
        long pos = 10 + size + ((flags & 0x10) != 0 ? 10 : 0);
        // tolerate zero padding written after the declared tag size
        for (int skipped = 0; r[pos] == 0 && skipped < 64 * 1024; skipped++) pos++;
        return Frames(r, pos);
    }

    /// <summary>Audio frames of one stream from <paramref name="pos"/> to the end</summary>
    private static CarveHit? Frames(CarveReader r, long pos)
    {
        long max = Math.Min(r.Limit, MaxMedia);
        var (first, key) = Frame(r, pos);
        if (first == 0) return null;
        int frames = 0;
        while (pos + 4 <= max)
        {
            var (len, k) = Frame(r, pos);
            if (len == 0 || k != key || pos + len > max) break;
            pos += len;
            frames++;
        }
        if (frames < 8) return null;
        if (r.Ascii(pos, 3) == "TAG" && pos + 128 <= max) pos += 128; // ID3v1
        return new CarveHit("mp3", "MP3 audio", pos);
    }
}
