namespace Purgia.Core.Recovery;

/// <summary>7-Zip archive: the header says where the end is</summary>
internal sealed class SevenZipFormat : CarveFormat
{
    public override string Name => "7Z";
    public override string[] Extensions { get; } = ["7z"];

    public override bool IsHeader(ReadOnlySpan<byte> b) => b[0] == '7' && b[1] == 'z' && b[2] == 0xBC && b[3] == 0xAF;

    public override CarveHit? Read(CarveReader r)
    {
        var sig = r.ReadBytes(0, 6);
        if (sig.Length != 6 || sig[2] != 0xBC || sig[3] != 0xAF || sig[4] != 0x27 || sig[5] != 0x1C) return null;
        long nextOffset = r.U64LE(12), nextSize = r.U64LE(20);
        if (nextOffset is < 0 or > MaxDocument || nextSize is <= 0 or > 1 << 30) return null;
        long total = 32 + nextOffset + nextSize;
        return total <= Math.Min(r.Limit, MaxDocument) ? new CarveHit("7z", "7-Zip archive", total) : null;
    }
}
