using System.Buffers.Binary;
using System.Security.Cryptography;

namespace Purgia.Core.Recovery.Mbr;

/// <summary>One of the four entries of a partition table; start and length in sectors</summary>
public readonly record struct MbrEntry(byte Status, byte Type, uint Start, uint Count)
{
    public const byte Protective = 0xEE, Dynamic = 0x42;

    /// <summary>Type 0 is unused for Windows too, whatever some tool left in the other fields</summary>
    public bool IsEmpty => Type == 0;
    /// <summary>Holds logical partitions instead of files</summary>
    public bool IsExtended => IsExtendedType(Type);
    public long End => (long)Start + Count;
    public bool Overlaps(MbrEntry o) => Start < o.End && o.Start < End;

    public static bool IsExtendedType(byte type) => type is 0x05 or 0x0F or 0x85;
}

/// <summary>Reads and builds the first sector of a disk: boot code, disk signature, four partitions and the end mark 55 AA</summary>
public static class MbrSector
{
    public const int Size = 512, BootCodeLength = 440;
    private const int SignatureAt = 440, TableAt = 446, EntrySize = 16, MarkAt = 510;

    public static bool HasMark(ReadOnlySpan<byte> b) => b.Length >= Size && b[MarkAt] == 0x55 && b[MarkAt + 1] == 0xAA;
    public static bool HasBootCode(ReadOnlySpan<byte> b) => b[..BootCodeLength].IndexOfAnyExcept((byte)0) >= 0;
    public static uint Signature(ReadOnlySpan<byte> b) => BinaryPrimitives.ReadUInt32LittleEndian(b[SignatureAt..]);

    public static MbrEntry Entry(ReadOnlySpan<byte> b, int index)
    {
        var e = b.Slice(TableAt + index * EntrySize, EntrySize);
        return new MbrEntry(e[0], e[4], BinaryPrimitives.ReadUInt32LittleEndian(e[8..]), BinaryPrimitives.ReadUInt32LittleEndian(e[12..]));
    }

    public static MbrEntry[] Entries(ReadOnlySpan<byte> b) => [Entry(b, 0), Entry(b, 1), Entry(b, 2), Entry(b, 3)];

    /// <summary>At least one partition, and all of them can exist on a disk of this size</summary>
    public static bool IsSane(IReadOnlyList<MbrEntry> entries, long sectors)
    {
        var used = entries.Where(e => !e.IsEmpty).ToList();
        if (used.Count == 0 || used.Count(e => e.Status == 0x80) > 1) return false;
        if (used.Any(e => e.Status is not (0 or 0x80) || e.Start == 0 || e.Count == 0 || e.End > sectors)) return false;
        for (int i = 0; i < used.Count; i++)
            for (int k = i + 1; k < used.Count; k++)
                if (used[i].Overlaps(used[k])) return false;
        return true;
    }

    /// <summary>SHA-256 of the sector</summary>
    public static string Checksum(ReadOnlySpan<byte> sector) => Convert.ToHexString(SHA256.HashData(sector[..Size]));

    public static byte[] WithMark(ReadOnlySpan<byte> sector)
    {
        var b = sector[..Size].ToArray();
        b[MarkAt] = 0x55;
        b[MarkAt + 1] = 0xAA;
        return b;
    }

    /// <summary>A sector with these partitions. Boot code and disk signature stay when the old sector had its end mark, otherwise they are not trusted</summary>
    /// <param name="newSignature">Used when there is none to keep; Windows tells disks apart by it</param>
    public static byte[] Build(ReadOnlySpan<byte> old, IReadOnlyList<MbrEntry> entries, uint newSignature)
    {
        var b = new byte[Size];
        if (HasMark(old)) old[..TableAt].CopyTo(b);
        if (Signature(b) == 0) BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(SignatureAt), newSignature);
        for (int i = 0; i < entries.Count; i++) Write(b.AsSpan(TableAt + i * EntrySize, EntrySize), entries[i]);
        return WithMark(b);
    }

    /// <summary>Copy of a sector with one unused entry filled, everything else stays byte for byte</summary>
    public static byte[] WithEntry(ReadOnlySpan<byte> sector, int index, MbrEntry entry)
    {
        var b = sector[..Size].ToArray();
        Write(b.AsSpan(TableAt + index * EntrySize, EntrySize), entry);
        return b;
    }

    /// <summary>The MBR of a GPT disk: one entry over the whole disk, so older programs do not take it for empty</summary>
    public static byte[] BuildProtective(ReadOnlySpan<byte> old, long sectors)
    {
        var b = new byte[Size];
        if (HasMark(old)) old[..BootCodeLength].CopyTo(b);
        Write(b.AsSpan(TableAt, EntrySize), new MbrEntry(0, MbrEntry.Protective, 1, (uint)Math.Min(sectors - 1, uint.MaxValue)));
        b[TableAt + 1] = 0;
        b[TableAt + 2] = 2; // the first sector after the MBR, as the UEFI specification wants it
        b[TableAt + 3] = 0;
        return WithMark(b);
    }

    private static void Write(Span<byte> e, MbrEntry entry)
    {
        e.Clear();
        if (entry.IsEmpty) return;
        e[0] = entry.Status;
        e[4] = entry.Type;
        // cylinder, head and sector: "too far for the old way of counting", the numbers below are used
        e[1] = e[5] = 0xFE;
        e[2] = e[3] = e[6] = e[7] = 0xFF;
        BinaryPrimitives.WriteUInt32LittleEndian(e[8..], entry.Start);
        BinaryPrimitives.WriteUInt32LittleEndian(e[12..], entry.Count);
    }
}
