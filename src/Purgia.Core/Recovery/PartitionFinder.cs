using System.Buffers.Binary;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Microsoft.Win32.SafeHandles;
using Purgia.Core.SystemTools;
using Purgia.Core.Util;

namespace Purgia.Core.Recovery;

/// <summary>Physical disk (\\.\PhysicalDriveN)</summary>
public sealed record PhysicalDisk(int Number, string Name, long Size)
{
    public string Path => $@"\\.\PhysicalDrive{Number}";
}

/// <summary>A file system found on a disk; <see cref="InTable"/> = false means it is lost or deleted</summary>
public sealed record FoundPartition(long Offset, long Size, string FileSystem, bool InTable, string Source);

/// <summary>Finds deleted and lost partitions by their boot sectors - also after the partition table was wiped or re-created</summary>
public static class PartitionFinder
{
    private const long MaxSectors = 1L << 50; // a damaged sector can claim any number

    /// <summary>File system and size in bytes of a boot sector, or null</summary>
    public static (string FileSystem, long Bytes, long MftLcn, int ClusterSize)? ParseBoot(byte[] b)
    {
        if (b.Length < 512 || b[510] != 0x55 || b[511] != 0xAA) return null;
        var oem = Encoding.ASCII.GetString(b, 3, 8);
        int bps = BinaryPrimitives.ReadUInt16LittleEndian(b.AsSpan(11));
        if (oem == "NTFS    ")
        {
            int spc = b[13] > 0x80 ? 1 << (256 - b[13]) : b[13];
            long sectors = BinaryPrimitives.ReadInt64LittleEndian(b.AsSpan(40));
            long mft = BinaryPrimitives.ReadInt64LittleEndian(b.AsSpan(48));
            if (bps is not (512 or 1024 or 2048 or 4096) || spc <= 0 || spc > 4096 || (spc & (spc - 1)) != 0
                || sectors is <= 0 or > MaxSectors || mft <= 0 || mft > sectors / spc) return null;
            return ("NTFS", sectors * bps, mft, bps * spc);
        }
        if (oem == "EXFAT   ")
        {
            int shift = b[108];
            long sectors = BinaryPrimitives.ReadInt64LittleEndian(b.AsSpan(72));
            if (shift is < 9 or > 12 || sectors is <= 0 or > MaxSectors) return null;
            return ("exFAT", sectors << shift, 0, 0);
        }
        if (FatVolume.LooksLikeFat(b))
        {
            long sectors = BinaryPrimitives.ReadUInt16LittleEndian(b.AsSpan(19));
            if (sectors == 0) sectors = BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan(32));
            if (sectors <= 0) return null;
            bool fat32 = BinaryPrimitives.ReadUInt16LittleEndian(b.AsSpan(22)) == 0;
            return (fat32 ? "FAT32" : "FAT", sectors * bps, 0, 0);
        }
        return null;
    }

    /// <summary>Partitions listed in the MBR or GPT, also logical ones: start offsets in bytes</summary>
    /// <param name="sector">Size of the sectors the table counts in; a GPT tells it by its place</param>
    public static HashSet<long> TableOffsets(Func<long, int, byte[]> read, int sector = 512)
    {
        var set = new HashSet<long>();
        var mbr = read(0, 512);
        if (mbr.Length < 512 || mbr[510] != 0x55 || mbr[511] != 0xAA) return set;
        bool gpt = false;
        for (int i = 0; i < 4; i++)
        {
            int e = 446 + i * 16;
            byte type = mbr[e + 4];
            long lba = BinaryPrimitives.ReadUInt32LittleEndian(mbr.AsSpan(e + 8));
            if (type == 0xEE) gpt = true;
            else if (type is 0x05 or 0x0F or 0x85) AddLogical(read, lba, sector, set);
            else if (type != 0 && lba > 0) set.Add(lba * sector);
        }
        if (!gpt) return set;
        static bool IsGpt(byte[] h) => h.Length >= 92 && Encoding.ASCII.GetString(h, 0, 8) == "EFI PART";
        var header = read(sector, 512);
        if (!IsGpt(header)) header = read(sector = sector == 512 ? 4096 : 512, 512); // an image does not say it
        if (!IsGpt(header)) return set;
        long entriesLba = BinaryPrimitives.ReadInt64LittleEndian(header.AsSpan(72));
        int count = (int)Math.Min(BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(80)), 256);
        int size = (int)BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(84));
        if (size is < 128 or > 1024 || entriesLba is <= 0 or > MaxSectors) return set;
        var entries = read(entriesLba * sector, count * size);
        for (int i = 0; i + 1 <= count && (i + 1) * size <= entries.Length; i++)
        {
            var e = entries.AsSpan(i * size);
            if (e[..16].IndexOfAnyExcept((byte)0) < 0) continue; // unused entry
            if (BinaryPrimitives.ReadInt64LittleEndian(e[32..]) is > 0 and <= MaxSectors and var lba) set.Add(lba * sector);
        }
        return set;
    }

    /// <summary>Logical partitions: a chain of small tables inside the extended partition, each names one partition and the next table</summary>
    private static void AddLogical(Func<long, int, byte[]> read, long extended, int sector, HashSet<long> set)
    {
        long table = extended;
        var seen = new HashSet<long>();
        while (table > 0 && seen.Count < 128 && seen.Add(table))
        {
            var b = read(table * sector, 512);
            if (b.Length < 512 || b[510] != 0x55 || b[511] != 0xAA) return;
            long first = BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan(446 + 8)), next = BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan(462 + 8));
            if (b[446 + 4] != 0 && first > 0) set.Add((table + first) * sector);
            table = b[462 + 4] is 0x05 or 0x0F or 0x85 && next > 0 ? extended + next : 0;
        }
    }

    /// <summary>Sector size of a physical disk; an image does not tell it</summary>
    private static int SectorSize(SafeFileHandle h) =>
        OperatingSystem.IsWindows() && DiskTest.DiskTestNative.Query(h, DiskTest.DiskTestNative.IOCTL_DISK_GET_DRIVE_GEOMETRY_EX, initial: 256) is { Length: >= 24 } g
        && BinaryPrimitives.ReadInt32LittleEndian(g.AsSpan(20)) == 4096 ? 4096 : 512;

    /// <summary>Scans the boot sector positions partitions use (sector 0, 63, every 1 MiB) and the table entries</summary>
    public static List<FoundPartition> Scan(string diskOrImage, IProgress<double>? progress, CancellationToken ct)
    {
        using var h = File.OpenHandle(diskOrImage, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        long length = Length(h);
        byte[] Read(long offset, int count)
        {
            if (offset < 0 || offset >= length) return Array.Empty<byte>(); // damaged structures can point anywhere
            // 4 KB reads also work on 4K-native disks
            long start = offset / 4096 * 4096;
            int pre = (int)(offset - start), len = (pre + count + 4095) / 4096 * 4096;
            var buf = new byte[len];
            int got = 0;
            try
            {
                while (got < len)
                {
                    int n = RandomAccess.Read(h, buf.AsSpan(got), start + got);
                    if (n <= 0) break;
                    got += n;
                }
            }
            catch (IOException) { return Array.Empty<byte>(); }
            if (got < pre + count) return Array.Empty<byte>();
            return buf.AsSpan(pre, count).ToArray();
        }

        var table = TableOffsets(Read, SectorSize(h));
        var positions = new SortedSet<long>(table) { 0, 63 * 512 };
        for (long off = 1 << 20; off < length; off += 1 << 20) positions.Add(off);

        LiveLog.Section($"Searching for partitions on {diskOrImage}");
        var found = new List<FoundPartition>();
        long coveredUntil = -1, done = 0;
        foreach (var off in positions)
        {
            ct.ThrowIfCancellationRequested();
            if ((++done & 255) == 0) progress?.Report((double)off / Math.Max(1, length));
            if (off < coveredUntil && !table.Contains(off)) continue; // inside a partition already found
            var boot = Read(off, 512);
            if (ParseBoot(boot) is not { } p) continue;
            long start = off;
            if (p.FileSystem == "NTFS" && !LooksLikeMft(Read(off + p.MftLcn * p.ClusterSize, 4)))
            {
                // NTFS keeps a backup boot sector in its last sector
                long backupStart = off - p.Bytes;
                if (backupStart < 0 || !LooksLikeMft(Read(backupStart + p.MftLcn * p.ClusterSize, 4))) continue;
                start = backupStart;
            }
            if (start + p.Bytes > length + (1 << 20) || found.Any(f => f.Offset == start)) continue;
            found.Add(new FoundPartition(start, p.Bytes, p.FileSystem, table.Contains(start), RecoveryVolume.PartitionSource(diskOrImage, start)));
            LiveLog.Done($"{p.FileSystem} at {ByteSize.Format(start)} · {ByteSize.Format(p.Bytes)}" + (table.Contains(start) ? "" : " · NOT in the partition table (lost or deleted)"));
            coveredUntil = Math.Max(coveredUntil, start + p.Bytes);
        }
        progress?.Report(1);
        return found;
    }

    private static bool LooksLikeMft(byte[] b) => b.Length >= 4 && b[0] == 'F' && b[1] == 'I' && b[2] == 'L' && b[3] == 'E';

    private static long Length(SafeFileHandle h)
    {
        try
        {
            long len = RandomAccess.GetLength(h);
            if (len > 0) return len;
        }
        catch { }
        if (OperatingSystem.IsWindows() && DeviceIoControl(h, 0x0007405C, IntPtr.Zero, 0, out long l, 8, out _, IntPtr.Zero)) return l;
        throw new Win32Exception(Marshal.GetLastWin32Error());
    }

    private const string ListScript = """
        Get-Disk | ForEach-Object { [pscustomobject]@{ Number = $_.Number; Name = [string]$_.FriendlyName; Size = [int64]$_.Size } } | ConvertTo-Json -Compress
        """;

    /// <summary>Physical disks of this PC</summary>
    public static async Task<List<PhysicalDisk>> ListDisksAsync(CancellationToken ct)
    {
        var list = new List<PhysicalDisk>();
        if (!OperatingSystem.IsWindows()) return list;
        var (code, output, _) = await PowerShellRunner.RunAsync(ListScript, ct);
        if (code != 0 || output.Trim().Length == 0) return list;
        using var doc = JsonDocument.Parse(output);
        var items = doc.RootElement.ValueKind == JsonValueKind.Array ? doc.RootElement.EnumerateArray().ToList() : new List<JsonElement> { doc.RootElement };
        foreach (var e in items)
            list.Add(new PhysicalDisk(e.GetProperty("Number").GetInt32(), e.GetProperty("Name").GetString() ?? "Disk", e.GetProperty("Size").GetInt64()));
        return list.OrderBy(d => d.Number).ToList();
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool DeviceIoControl(SafeFileHandle h, uint code, IntPtr inBuf, int inSize, out long outBuf, int outSize, out int returned, IntPtr overlapped);
}
