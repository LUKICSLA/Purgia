using System.Buffers.Binary;
using System.Text;

namespace Purgia.Core.DiskTest;

/// <summary>A file system (or container) recognized from the first bytes of a partition</summary>
/// <param name="Name">"NTFS", "ext4", "APFS", "LUKS"…</param>
/// <param name="Family">Windows, Linux, Apple, Optical, Container or Other – drives the hints in the UI</param>
/// <param name="Label">Volume label when it is stored in the superblock</param>
/// <param name="BlockSize">Cluster / block size in bytes, 0 = unknown</param>
/// <param name="Size">Size of the file system in bytes, 0 = unknown</param>
/// <param name="DataOffset">Byte offset (from the partition start) where cluster/block 0 used by the file system starts</param>
public sealed record FsInfo(string Name, string Family, string? Label = null, int BlockSize = 0, long Size = 0, long DataOffset = 0)
{
    /// <summary>Windows can mount it and chkdsk can check it</summary>
    public bool ChkdskSupported => Name is "NTFS" or "FAT12" or "FAT16" or "FAT32" or "exFAT";

    /// <summary>Windows mounts it natively (affected files can be listed through the volume)</summary>
    public bool WindowsNative => Name is "NTFS" or "FAT12" or "FAT16" or "FAT32" or "exFAT" or "ReFS";

    public static readonly FsInfo Unknown = new("Unknown", "Other");
}

/// <summary>Recognizes file systems by their signatures – works on raw bytes, so also for partitions Windows cannot mount</summary>
public static class FileSystemProbe
{
    /// <summary>How many bytes from the partition start <see cref="Detect"/> wants (covers Btrfs, ReiserFS, JFS, ISO 9660 and UDF)</summary>
    public const int HeadBytes = 128 * 1024;

    /// <summary>Recognizes the file system in the first bytes of a partition (ideally <see cref="HeadBytes"/>); null = not recognized</summary>
    public static FsInfo? Detect(ReadOnlySpan<byte> b)
    {
        if (b.Length < 512) return null;

        // ---------- Windows / boot-sector based (offset 3 = OEM name)
        string oem = Ascii(b, 3, 8);
        if (oem == "NTFS    ")
        {
            int bps = U16(b, 11);
            int spc = b[13] > 0x80 ? 1 << (256 - b[13]) : b[13];
            long sectors = I64(b, 40);
            return new FsInfo("NTFS", "Windows", null, bps * spc, sectors * bps);
        }
        if (oem == "EXFAT   ")
        {
            int bpsShift = b[108], spcShift = b[109];
            long sectors = I64(b, 72);
            long heap = U32(b, 88);
            if (bpsShift is >= 9 and <= 12 && spcShift <= 25)
                return new FsInfo("exFAT", "Windows", null, 1 << (bpsShift + spcShift), sectors << bpsShift, heap << bpsShift);
        }
        if (oem == "-FVE-FS-") return new FsInfo("BitLocker", "Container");
        if (Ascii(b, 3, 4) == "ReFS")
            return new FsInfo("ReFS", "Windows");
        if (FatGeometry.TryParse(b, out var fat))
            return new FsInfo(fat.Kind, "Windows", fat.Label, fat.ClusterSize, fat.TotalBytes, fat.DataOffset);

        // ---------- containers
        if (b[0] == 'L' && b[1] == 'U' && b[2] == 'K' && b[3] == 'S' && b[4] == 0xBA && b[5] == 0xBE) return new FsInfo("LUKS", "Container");
        if (Ascii(b, 512, 8) == "LABELONE" && b.Length >= 544 && Ascii(b, 536, 8) == "LVM2 001") return new FsInfo("LVM2", "Container");
        if (b.Length >= 4096 + 4 && U32(b, 4096) == 0xA92B4EFC) return new FsInfo("Linux RAID", "Container");
        if (Ascii(b, 0, 4) == "XFSB")
        {
            int bs = (int)BinaryPrimitives.ReadUInt32BigEndian(b[4..]);
            long blocks = BinaryPrimitives.ReadInt64BigEndian(b[8..]);
            return new FsInfo("XFS", "Linux", Label(b, 108, 12), bs, blocks * bs);
        }

        // ---------- Apple
        if (Ascii(b, 32, 4) == "NXSB")
        {
            int bs = (int)U32(b, 36);
            long blocks = I64(b, 40);
            return new FsInfo("APFS", "Apple", null, bs, blocks * bs);
        }

        // ---------- superblock at 1024
        if (b.Length >= 2048)
        {
            if (U16(b, 1024 + 56) == 0xEF53)
            {
                int bs = 1024 << (int)Math.Min(U32(b, 1024 + 24), 6);
                long blocks = U32(b, 1024 + 4);
                uint compat = U32(b, 1024 + 92), incompat = U32(b, 1024 + 96), roCompat = U32(b, 1024 + 100);
                if ((incompat & 0x80) != 0) blocks |= (long)U32(b, 1024 + 0x150) << 32; // 64bit
                // ext4: extents, flex_bg or 64bit; ext3: has_journal; otherwise ext2
                string name = (incompat & (0x40 | 0x80 | 0x200)) != 0 || (roCompat & 0x8) != 0 ? "ext4" : (compat & 0x4) != 0 ? "ext3" : "ext2";
                return new FsInfo(name, "Linux", Label(b, 1024 + 120, 16), bs, blocks * bs);
            }
            string hfs = Ascii(b, 1024, 2);
            if ((hfs == "H+" || hfs == "HX") && BinaryPrimitives.ReadUInt16BigEndian(b[1026..]) is 4 or 5)
            {
                int bs = (int)BinaryPrimitives.ReadUInt32BigEndian(b[(1024 + 40)..]);
                long blocks = BinaryPrimitives.ReadUInt32BigEndian(b[(1024 + 44)..]);
                return new FsInfo(hfs == "H+" ? "HFS+" : "HFSX", "Apple", null, bs, blocks * bs);
            }
            if (U32(b, 1024) == 0xF2F52010) return new FsInfo("F2FS", "Linux", null, 4096);
        }

        // ---------- Linux swap (signature in the last 10 bytes of the first page)
        foreach (int page in new[] { 4096, 8192, 16384, 65536 })
            if (b.Length >= page)
            {
                var sig = Ascii(b, page - 10, 10);
                if (sig is "SWAPSPACE2" or "SWAP-SPACE") return new FsInfo("Linux swap", "Linux", Label(b, 1024 + 28, 16), page);
            }

        // ---------- deeper signatures
        if (b.Length >= 32768 + 4 && Ascii(b, 32768, 4) == "JFS1") return new FsInfo("JFS", "Linux");
        if (b.Length >= 0x8000 + 8)
        {
            var vd = Ascii(b, 0x8001, 5);
            if (vd == "CD001") return new FsInfo("ISO 9660", "Optical", Label(b, 0x8000 + 40, 32), 2048);
            if (vd is "BEA01" or "NSR02" or "NSR03") return new FsInfo("UDF", "Optical", null, 2048);
        }
        if (b.Length >= 65536 + 64)
        {
            var r = Ascii(b, 65536 + 52, 9);
            if (r is "ReIsErFs\0" or "ReIsEr2Fs" or "ReIsEr3Fs") return new FsInfo("ReiserFS", "Linux", null, U16(b, 65536 + 44));
        }
        if (b.Length >= 0x10040 + 8 && Ascii(b, 0x10040, 8) == "_BHRfS_M")
        {
            int bs = (int)U32(b, 0x10000 + 0x90);
            long bytes = I64(b, 0x10000 + 0x70);
            return new FsInfo("Btrfs", "Linux", Label(b, 0x10000 + 0x12B, 64), bs, bytes);
        }
        return null;
    }

    /// <summary>Name for a partition type when the content is not readable (no admin rights, encrypted)</summary>
    public static string GptTypeName(Guid type) => GptTypes.TryGetValue(type, out var n) ? n : type == Guid.Empty ? "Unused" : "Unknown type";

    public static string MbrTypeName(byte type) => type switch
    {
        0x01 => "FAT12",
        0x04 or 0x06 or 0x0E => "FAT16",
        0x05 or 0x0F or 0x85 => "Extended",
        0x07 => "NTFS / exFAT",
        0x0B or 0x0C => "FAT32",
        0x11 or 0x14 or 0x16 or 0x1E => "Hidden FAT",
        0x17 => "Hidden NTFS",
        0x1B or 0x1C => "Hidden FAT32",
        0x27 => "Windows recovery",
        0x42 => "Windows dynamic disk",
        0x82 => "Linux swap",
        0x83 => "Linux",
        0x8E => "Linux LVM",
        0xA5 => "FreeBSD",
        0xA6 => "OpenBSD",
        0xA8 => "macOS UFS",
        0xAB => "macOS boot",
        0xAF => "HFS / HFS+",
        0xDE => "Dell utility",
        0xEE => "GPT protective",
        0xEF => "EFI system",
        0xFD => "Linux RAID",
        _ => $"Type 0x{type:X2}",
    };

    private static readonly Dictionary<Guid, string> GptTypes = new()
    {
        [new("C12A7328-F81F-11D2-BA4B-00A0C93EC93B")] = "EFI system",
        [new("E3C9E316-0B5C-4DB8-817D-F92DF00215AE")] = "Microsoft reserved",
        [new("EBD0A0A2-B9E5-4433-87C0-68B6B72699C7")] = "Basic data",
        [new("DE94BBA4-06D1-4D40-A16A-BFD50179D6AC")] = "Windows recovery",
        [new("5808C8AA-7E8F-42E0-85D2-E1E90434CFB3")] = "Dynamic disk metadata",
        [new("AF9B60A0-1431-4F62-BC68-3311714A69AD")] = "Dynamic disk data",
        [new("E75CAF8F-F680-4CEE-AFA3-B001E56EFC2D")] = "Storage Spaces",
        [new("21686148-6449-6E6F-744E-656564454649")] = "BIOS boot",
        [new("0FC63DAF-8483-4772-8E79-3D69D8477DE4")] = "Linux file system",
        [new("4F68BCE3-E8CD-4DB1-96E7-FBCAF984B709")] = "Linux root (x86-64)",
        [new("B921B045-1DF0-41C3-AF44-4C6F280D3FAE")] = "Linux root (ARM64)",
        [new("933AC7E1-2EB4-4F13-B844-0E14E2AEF915")] = "Linux /home",
        [new("BC13C2FF-59E6-4262-A352-B275FD6F7172")] = "Linux /boot",
        [new("0657FD6D-A4AB-43C4-84E5-0933C84B4F4F")] = "Linux swap",
        [new("E6D6D379-F507-44C2-A23C-238F2A3DF928")] = "Linux LVM",
        [new("A19D880F-05FC-4D3B-A006-743F0F84911E")] = "Linux RAID",
        [new("CA7D7CCB-63ED-4C53-861C-1742536059CC")] = "Linux LUKS",
        [new("7C3457EF-0000-11AA-AA11-00306543ECAC")] = "Apple APFS",
        [new("48465300-0000-11AA-AA11-00306543ECAC")] = "Apple HFS+",
        [new("426F6F74-0000-11AA-AA11-00306543ECAC")] = "Apple boot",
        [new("516E7CB4-6ECF-11D6-8FF8-00022D09712B")] = "FreeBSD data",
        [new("516E7CBA-6ECF-11D6-8FF8-00022D09712B")] = "FreeBSD ZFS",
        [new("6A898CC3-1DD2-11B2-99A6-080020736631")] = "ZFS",
        [new("FE3A2A5D-4F32-41A7-B725-ACCC3285A309")] = "ChromeOS kernel",
        [new("3CB8E202-3B7E-47DD-8A3C-7FF2A13CFCEC")] = "ChromeOS root",
    };

    // ------------------------------------------------------------------ helpers

    private static string Ascii(ReadOnlySpan<byte> b, int offset, int count) =>
        offset + count <= b.Length ? Encoding.Latin1.GetString(b.Slice(offset, count)) : "";

    private static string? Label(ReadOnlySpan<byte> b, int offset, int count)
    {
        if (offset + count > b.Length) return null;
        var s = b.Slice(offset, count);
        int end = s.IndexOf((byte)0);
        if (end >= 0) s = s[..end];
        var text = Encoding.UTF8.GetString(s).Trim();
        return text.Length == 0 || text == "NO NAME" || text.Any(char.IsControl) ? null : text;
    }

    private static int U16(ReadOnlySpan<byte> b, int o) => o + 2 <= b.Length ? BinaryPrimitives.ReadUInt16LittleEndian(b[o..]) : 0;
    private static uint U32(ReadOnlySpan<byte> b, int o) => o + 4 <= b.Length ? BinaryPrimitives.ReadUInt32LittleEndian(b[o..]) : 0;
    private static long I64(ReadOnlySpan<byte> b, int o) => o + 8 <= b.Length ? BinaryPrimitives.ReadInt64LittleEndian(b[o..]) : 0;
}

/// <summary>FAT12/16/32 boot sector: where the data area (cluster 2) starts – needed to turn a disk offset into a cluster</summary>
public readonly record struct FatGeometry(string Kind, int BytesPerSector, int ClusterSize, long DataOffset, long TotalBytes, string? Label)
{
    public static bool TryParse(ReadOnlySpan<byte> b, out FatGeometry g)
    {
        g = default;
        if (b.Length < 512 || b[510] != 0x55 || b[511] != 0xAA) return false;
        if (b[0] != 0xEB && b[0] != 0xE9) return false;
        int bps = BinaryPrimitives.ReadUInt16LittleEndian(b[11..]);
        int spc = b[13];
        int reserved = BinaryPrimitives.ReadUInt16LittleEndian(b[14..]);
        int fats = b[16];
        int rootEntries = BinaryPrimitives.ReadUInt16LittleEndian(b[17..]);
        long sectors = BinaryPrimitives.ReadUInt16LittleEndian(b[19..]);
        if (sectors == 0) sectors = BinaryPrimitives.ReadUInt32LittleEndian(b[32..]);
        long fatSize = BinaryPrimitives.ReadUInt16LittleEndian(b[22..]);
        bool fat32 = fatSize == 0;
        if (fat32) fatSize = BinaryPrimitives.ReadUInt32LittleEndian(b[36..]);
        if (bps is not (512 or 1024 or 2048 or 4096) || spc == 0 || (spc & (spc - 1)) != 0 || reserved == 0 || fats is < 1 or > 4 || sectors == 0 || fatSize == 0)
            return false;
        long rootSectors = ((long)rootEntries * 32 + bps - 1) / bps;
        long dataStart = reserved + fats * fatSize + rootSectors;
        if (dataStart >= sectors) return false;
        long clusters = (sectors - dataStart) / spc;
        string kind = fat32 ? "FAT32" : clusters < 4085 ? "FAT12" : "FAT16";
        int labelAt = fat32 ? 71 : 43;
        var raw = b.Slice(labelAt, 11);
        string? label = b[fat32 ? 66 : 38] == 0x29 ? Encoding.Latin1.GetString(raw).Trim() : null;
        if (label is "" or "NO NAME") label = null;
        g = new FatGeometry(kind, bps, bps * spc, dataStart * bps, sectors * bps, label);
        return true;
    }
}
