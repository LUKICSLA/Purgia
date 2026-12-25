using System.Buffers.Binary;

namespace Purgia.Core.Recovery;

/// <summary>Sizes from the boot sector of an NTFS volume, already checked to make sense</summary>
internal readonly record struct NtfsBoot(int BytesPerSector, int SectorsPerCluster, long Sectors, long MftLcn, int RecordSize)
{
    private const long MaxSectors = 1L << 50; // a damaged sector can claim any number

    public int ClusterSize => BytesPerSector * SectorsPerCluster;

    public static bool IsNtfs(ReadOnlySpan<byte> b) => b.Length >= 512 && b.Slice(3, 8).SequenceEqual("NTFS    "u8);

    public static NtfsBoot? Parse(ReadOnlySpan<byte> b)
    {
        if (!IsNtfs(b)) return null;
        int sector = BinaryPrimitives.ReadUInt16LittleEndian(b[0x0B..]);
        int perCluster = b[0x0D] <= 0x80 ? b[0x0D] : 1 << (256 - b[0x0D]); // large clusters are stored as a negative power of two
        long sectors = BinaryPrimitives.ReadInt64LittleEndian(b[0x28..]);
        long mft = BinaryPrimitives.ReadInt64LittleEndian(b[0x30..]);
        if (sector is not (512 or 1024 or 2048 or 4096) || perCluster is <= 0 or > 4096 || !int.IsPow2(perCluster)
            || sectors is <= 0 or > MaxSectors || mft <= 0 || mft >= sectors / perCluster) return null;
        sbyte record = (sbyte)b[0x40];
        return new NtfsBoot(sector, perCluster, sectors, mft, record > 0 ? record * sector * perCluster : 1 << -record);
    }
}

/// <summary>Reading of one MFT record; every length comes from the disk and is checked before use</summary>
internal static class NtfsRecord
{
    public const int AttributeHeader = 24;

    public static bool IsFile(ReadOnlySpan<byte> r) => r.Length >= 48 && r[..4].SequenceEqual("FILE"u8);

    /// <summary>NTFS replaces the last two bytes of every 512 with a counter to notice half-written records; puts them back, false = damaged</summary>
    public static bool Fix(Span<byte> r)
    {
        int offset = U16(r, 4), count = U16(r, 6);
        if (count < 2 || offset + count * 2 > r.Length || (count - 1) * 512 > r.Length) return false;
        var counter = U16(r, offset);
        for (int i = 1; i < count; i++)
        {
            int end = i * 512 - 2;
            if (U16(r, end) != counter) return false;
            r.Slice(offset + i * 2, 2).CopyTo(r[end..]);
        }
        return true;
    }

    public static int FirstAttribute(ReadOnlySpan<byte> r) => U16(r, 0x14);

    /// <summary>Type and length of the attribute at <paramref name="offset"/>; false at the end of the record or when it is damaged</summary>
    public static bool Attribute(ReadOnlySpan<byte> r, int offset, out uint type, out int length)
    {
        type = 0;
        length = 0;
        if (offset <= 0 || offset + AttributeHeader > r.Length) return false;
        type = BinaryPrimitives.ReadUInt32LittleEndian(r[offset..]);
        if (type == 0xFFFFFFFF) return false;
        length = BinaryPrimitives.ReadInt32LittleEndian(r[(offset + 4)..]);
        return length >= AttributeHeader && length <= r.Length - offset;
    }

    private static ushort U16(ReadOnlySpan<byte> r, int at) => BinaryPrimitives.ReadUInt16LittleEndian(r[at..]);
}

/// <summary>Places of a file on the disk, decoded one by one from a non-resident attribute</summary>
internal ref struct NtfsRuns
{
    private readonly ReadOnlySpan<byte> _a;
    private int _at;
    private long _lcn;

    public NtfsRuns(ReadOnlySpan<byte> attribute)
    {
        _a = attribute;
        _at = attribute.Length >= 0x22 ? BinaryPrimitives.ReadUInt16LittleEndian(attribute[0x20..]) : attribute.Length;
    }

    /// <summary>Next run in clusters; LCN -1 = sparse (no place on the disk). False at the end or at damaged data</summary>
    public bool Next(out long lcn, out long length)
    {
        lcn = length = 0;
        if (_at >= _a.Length || _a[_at] == 0) return false;
        int lengthBytes = _a[_at] & 0x0F, offsetBytes = _a[_at] >> 4;
        _at++;
        if (lengthBytes is 0 or > 8 || offsetBytes > 8 || _at + lengthBytes + offsetBytes > _a.Length) return Stop();
        length = Number(lengthBytes, signed: false);
        if (length is <= 0 or > 1L << 40) return Stop();
        if (offsetBytes == 0) { lcn = -1; return true; }
        _lcn += Number(offsetBytes, signed: true);
        if (_lcn < 0) return Stop();
        lcn = _lcn;
        return true;
    }

    private bool Stop()
    {
        _at = _a.Length;
        return false;
    }

    private long Number(int bytes, bool signed)
    {
        long v = 0;
        for (int i = 0; i < bytes; i++) v |= (long)_a[_at + i] << (8 * i);
        if (signed && bytes < 8 && (_a[_at + bytes - 1] & 0x80) != 0) v -= 1L << (8 * bytes);
        _at += bytes;
        return v;
    }
}
