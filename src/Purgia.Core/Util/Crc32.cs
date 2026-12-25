namespace Purgia.Core.Util;

/// <summary>CRC-32 as used by PNG, ZIP and RAR; <see cref="Add"/> can be called piece by piece</summary>
public struct Crc32
{
    private static readonly uint[] Table = Enumerable.Range(0, 256).Select(n =>
    {
        uint c = (uint)n;
        for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
        return c;
    }).ToArray();

    private uint _inverted; // the running value starts as all ones, so its inverse starts as zero

    public readonly uint Value => _inverted;

    public void Add(ReadOnlySpan<byte> data)
    {
        uint c = ~_inverted;
        foreach (var b in data) c = Table[(c ^ b) & 0xFF] ^ (c >> 8);
        _inverted = ~c;
    }

    public static uint Of(ReadOnlySpan<byte> data)
    {
        var crc = new Crc32();
        crc.Add(data);
        return crc.Value;
    }
}
