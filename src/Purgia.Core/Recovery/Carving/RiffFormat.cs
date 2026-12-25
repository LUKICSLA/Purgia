namespace Purgia.Core.Recovery;

/// <summary>RIFF: WAV, AVI and WebP</summary>
internal sealed class RiffFormat : CarveFormat
{
    public override string Name => "WAV / AVI / WEBP";
    public override string[] Extensions { get; } = ["wav", "avi", "webp"];
    public override long MaxSize => MaxMedia;

    public override bool IsHeader(ReadOnlySpan<byte> b) => b.StartsWith("RIFF"u8);

    public override CarveHit? Read(CarveReader r)
    {
        long size = r.U32LE(4) + 8;
        var form = r.Ascii(8, 4);
        var chunk = r.Ascii(12, 4);
        if (size < 20 || size > Math.Min(r.Limit, MaxMedia) || chunk.Length != 4 || !chunk.All(c => c is >= ' ' and <= '~')) return null;
        return form switch
        {
            "WAVE" => new CarveHit("wav", "WAV audio", size),
            "AVI " => new CarveHit("avi", "AVI video", size),
            "WEBP" => new CarveHit("webp", "WebP image", size),
            _ => null,
        };
    }
}
