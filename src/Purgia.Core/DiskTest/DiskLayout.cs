using System.Buffers.Binary;
using System.Text;
using Purgia.Core.Util;

namespace Purgia.Core.DiskTest;

/// <summary>A physical disk; read without administrator rights</summary>
public sealed record DiskInfo(int Number, string Model, string Serial, string Bus, long Size,
    int LogicalSectorSize, int PhysicalSectorSize, bool? IsSsd, bool Removable)
{
    public string Path => $@"\\.\PhysicalDrive{Number}";
    public string MediaText => IsSsd switch { true => "SSD", false => "HDD", _ => Removable ? "Removable" : "Unknown media" };
}

public enum AreaKind
{
    Partition,
    Unallocated,
    /// <summary>MBR / GPT and the reserved space before the first partition, or the backup GPT at the end</summary>
    PartitionTable,
}

/// <summary>A partition or a gap on a disk</summary>
public sealed class DiskArea
{
    public AreaKind Kind { get; init; }
    /// <summary>Windows partition number (1-based), 0 for gaps</summary>
    public int Number { get; init; }
    public long Offset { get; init; }
    public long Length { get; init; }
    public long End => Offset + Length;
    /// <summary>Partition type from the table ("Basic data", "Linux file system", "NTFS / exFAT"…)</summary>
    public string TypeName { get; init; } = "";
    /// <summary>GPT partition name</summary>
    public string? Name { get; init; }
    public Guid GptType { get; init; }
    public byte MbrType { get; init; }

    /// <summary>File system recognized from the content (needs administrator rights)</summary>
    public FsInfo? Fs { get; set; }
    /// <summary>"\\?\Volume{…}\" when Windows mounted it</summary>
    public string? VolumePath { get; set; }
    /// <summary>"C:" when it has a drive letter</summary>
    public string? Letter { get; set; }
    /// <summary>Other mount points (folders)</summary>
    public List<string> MountPoints { get; } = new();
    /// <summary>File system as Windows reports it for a mounted volume</summary>
    public string? WindowsFs { get; set; }
    public string? Label { get; set; }

    public string FileSystemText => Kind switch
    {
        AreaKind.Unallocated => "Unallocated",
        AreaKind.PartitionTable => "Partition table",
        _ => Fs?.Name ?? WindowsFs ?? TypeName,
    };

    public string DisplayLabel => Label ?? Fs?.Label ?? Name ?? "";

    public string Describe()
    {
        if (Kind == AreaKind.Unallocated) return $"Unallocated · {ByteSize.Format(Length)}";
        if (Kind == AreaKind.PartitionTable) return $"Partition table area · {ByteSize.Format(Length)}";
        var parts = new List<string> { $"Partition {Number}" };
        if (Letter is not null) parts.Add(Letter);
        parts.Add(FileSystemText);
        if (DisplayLabel.Length > 0) parts.Add(DisplayLabel);
        parts.Add(ByteSize.Format(Length));
        return string.Join(" · ", parts);
    }

    public override string ToString() => Describe();
}

/// <summary>Disk with its partition table and gaps, sorted by offset</summary>
public sealed class DiskMap
{
    public required DiskInfo Disk { get; init; }
    /// <summary>"GPT", "MBR" or "RAW" (no partition table)</summary>
    public required string Style { get; init; }
    public required List<DiskArea> Areas { get; init; }
    /// <summary>Partition contents could be read (administrator rights)</summary>
    public bool ContentProbed { get; init; }

    public IEnumerable<DiskArea> Partitions => Areas.Where(a => a.Kind == AreaKind.Partition);

    /// <summary>Area containing a disk offset</summary>
    public DiskArea? Find(long offset)
    {
        int lo = 0, hi = Areas.Count - 1;
        while (lo <= hi)
        {
            int mid = (lo + hi) / 2;
            var a = Areas[mid];
            if (offset < a.Offset) hi = mid - 1;
            else if (offset >= a.End) lo = mid + 1;
            else return a;
        }
        return null;
    }
}

/// <summary>Raw partition entry from IOCTL_DISK_GET_DRIVE_LAYOUT_EX</summary>
public readonly record struct LayoutEntry(int Number, long Offset, long Length, Guid GptType, byte MbrType, string? Name);

/// <summary>Disks, partition tables, file systems and mounted volumes – for all file systems, also those Windows cannot mount</summary>
public static class DiskInventory
{
    /// <summary>Physical disks of this PC (no administrator rights needed)</summary>
    public static List<DiskInfo> ListDisks()
    {
        var list = new List<DiskInfo>();
        if (!OperatingSystem.IsWindows()) return list;
        for (int n = 0; n < 64; n++)
        {
            using var h = DiskTestNative.Open($@"\\.\PhysicalDrive{n}", 0);
            if (h.IsInvalid) continue;
            var geo = DiskTestNative.Query(h, DiskTestNative.IOCTL_DISK_GET_DRIVE_GEOMETRY_EX, initial: 256);
            if (geo is null || geo.Length < 32) continue;
            int logical = BinaryPrimitives.ReadInt32LittleEndian(geo.AsSpan(20));
            long size = BinaryPrimitives.ReadInt64LittleEndian(geo.AsSpan(24));
            if (size <= 0) continue; // card reader without a card

            string model = $"Disk {n}", serial = "", bus = "";
            bool removable = false;
            if (DiskTestNative.StorageProperty(h, 0) is { Length: >= 36 } d)
            {
                removable = d[10] != 0;
                string vendor = DescriptorString(d, BinaryPrimitives.ReadInt32LittleEndian(d.AsSpan(12)));
                string product = DescriptorString(d, BinaryPrimitives.ReadInt32LittleEndian(d.AsSpan(16)));
                serial = DescriptorString(d, BinaryPrimitives.ReadInt32LittleEndian(d.AsSpan(24)));
                bus = BusName(BinaryPrimitives.ReadInt32LittleEndian(d.AsSpan(28)));
                var name = (vendor.Length > 0 && !product.StartsWith(vendor, StringComparison.OrdinalIgnoreCase) ? vendor + " " : "") + product;
                if (name.Trim().Length > 0) model = name.Trim();
            }
            int physical = logical;
            if (DiskTestNative.StorageProperty(h, 6) is { Length: >= 24 } a)
            {
                int p = BinaryPrimitives.ReadInt32LittleEndian(a.AsSpan(20));
                if (p >= logical && p <= 64 * 1024) physical = p;
            }
            bool? ssd = null;
            if (DiskTestNative.StorageProperty(h, 7) is { Length: >= 9 } s) ssd = s[8] == 0;
            list.Add(new DiskInfo(n, model, serial, bus, size, logical > 0 ? logical : 512, physical > 0 ? physical : 512, ssd, removable));
        }
        return list;
    }

    /// <summary>Partitions, gaps, mounted volumes and – with administrator rights – the file system found in each partition</summary>
    public static DiskMap ReadLayout(DiskInfo disk)
    {
        string style = "RAW";
        var entries = new List<LayoutEntry>();
        if (OperatingSystem.IsWindows())
        {
            using var h = DiskTestNative.Open(disk.Path, 0);
            if (!h.IsInvalid && DiskTestNative.Query(h, DiskTestNative.IOCTL_DISK_GET_DRIVE_LAYOUT_EX, initial: 16 * 1024) is { } buf)
                (style, entries) = ParseLayout(buf);
        }

        var areas = entries.Select(e => new DiskArea
        {
            Kind = AreaKind.Partition, Number = e.Number, Offset = e.Offset, Length = e.Length, GptType = e.GptType, MbrType = e.MbrType,
            Name = string.IsNullOrWhiteSpace(e.Name) ? null : e.Name,
            TypeName = style == "GPT" ? FileSystemProbe.GptTypeName(e.GptType) : FileSystemProbe.MbrTypeName(e.MbrType),
        }).ToList();

        if (OperatingSystem.IsWindows()) AttachVolumes(disk.Number, areas, areas.Count == 0 ? disk.Size : 0);

        bool probed = false;
        if (OperatingSystem.IsWindows())
        {
            using var raw = DiskTestNative.Open(disk.Path, DiskTestNative.GENERIC_READ);
            if (!raw.IsInvalid)
            {
                probed = true;
                // a disk without a partition table can still hold a file system (USB stick formatted as a "superfloppy")
                if (areas.Count == 0 && ReadHead(raw, 0, disk) is { } head0 && FileSystemProbe.Detect(head0) is { } fs0)
                    areas.Add(new DiskArea { Kind = AreaKind.Partition, Number = 0, Offset = 0, Length = disk.Size, TypeName = "Whole disk", Fs = fs0 });
                foreach (var a in areas)
                    if (a.Fs is null && ReadHead(raw, a.Offset, disk) is { } head)
                        a.Fs = FileSystemProbe.Detect(head);
            }
        }
        return new DiskMap { Disk = disk, Style = style, Areas = ComputeAreas(areas, disk.Size, style), ContentProbed = probed };
    }

    /// <summary>Parses DRIVE_LAYOUT_INFORMATION_EX; skips unused and extended (container) MBR entries</summary>
    public static (string Style, List<LayoutEntry> Entries) ParseLayout(ReadOnlySpan<byte> b)
    {
        var list = new List<LayoutEntry>();
        if (b.Length < 48) return ("RAW", list);
        int partitionStyle = BinaryPrimitives.ReadInt32LittleEndian(b);
        int count = BinaryPrimitives.ReadInt32LittleEndian(b[4..]);
        string style = partitionStyle switch { 0 => "MBR", 1 => "GPT", _ => "RAW" };
        const int first = 48, size = 144;
        for (int i = 0; i < count && first + (i + 1) * size <= b.Length; i++)
        {
            var e = b.Slice(first + i * size, size);
            long offset = BinaryPrimitives.ReadInt64LittleEndian(e[8..]);
            long length = BinaryPrimitives.ReadInt64LittleEndian(e[16..]);
            int number = BinaryPrimitives.ReadInt32LittleEndian(e[24..]);
            int entryStyle = BinaryPrimitives.ReadInt32LittleEndian(e);
            if (length <= 0) continue;
            if (entryStyle == 1)
            {
                var type = new Guid(e.Slice(32, 16));
                if (type == Guid.Empty) continue;
                var name = Encoding.Unicode.GetString(e.Slice(72, 72)).TrimEnd('\0');
                list.Add(new LayoutEntry(number, offset, length, type, 0, name));
            }
            else
            {
                byte type = e[32];
                if (type is 0 or 0x05 or 0x0F or 0x85) continue;
                list.Add(new LayoutEntry(number, offset, length, Guid.Empty, type, null));
            }
        }
        return (style, list.OrderBy(x => x.Offset).ToList());
    }

    /// <summary>Adds the gaps between partitions so every byte of the disk belongs to an area</summary>
    public static List<DiskArea> ComputeAreas(List<DiskArea> partitions, long diskSize, string style)
    {
        var result = new List<DiskArea>();
        long pos = 0;
        foreach (var p in partitions.OrderBy(p => p.Offset))
        {
            if (p.Offset < pos) continue; // overlapping entry (damaged table) - keep the first one
            if (p.Offset > pos) result.Add(Gap(pos, p.Offset - pos, pos == 0 && style != "RAW"));
            result.Add(p);
            pos = p.End;
        }
        if (pos < diskSize)
        {
            long len = diskSize - pos;
            // GPT keeps a backup table in the last 33 sectors - a small tail is that, not free space
            result.Add(Gap(pos, len, style == "GPT" && len < (1 << 20) || pos == 0 && style != "RAW"));
        }
        return result;

        static DiskArea Gap(long offset, long length, bool table) => new()
        {
            Kind = table ? AreaKind.PartitionTable : AreaKind.Unallocated, Offset = offset, Length = length,
            TypeName = table ? "Partition table" : "Unallocated",
        };
    }

    /// <summary>Matches Windows volumes (also those without a letter) to partitions by disk number and offset</summary>
    private static void AttachVolumes(int diskNumber, List<DiskArea> areas, long rawDiskSize)
    {
        foreach (var volume in SafeVolumeNames())
        {
            using var h = DiskTestNative.Open(volume.TrimEnd('\\'), 0);
            if (h.IsInvalid) continue;
            var ext = DiskTestNative.Query(h, DiskTestNative.IOCTL_VOLUME_GET_VOLUME_DISK_EXTENTS, initial: 256);
            if (ext is null || ext.Length < 32) continue;
            int n = BinaryPrimitives.ReadInt32LittleEndian(ext);
            for (int i = 0; i < n && 8 + (i + 1) * 24 <= ext.Length; i++)
            {
                int disk = BinaryPrimitives.ReadInt32LittleEndian(ext.AsSpan(8 + i * 24));
                long start = BinaryPrimitives.ReadInt64LittleEndian(ext.AsSpan(16 + i * 24));
                if (disk != diskNumber) continue;
                var area = areas.FirstOrDefault(a => a.Offset == start);
                if (area is null && rawDiskSize > 0 && start == 0)
                {
                    // superfloppy: the volume is the whole disk
                    area = new DiskArea { Kind = AreaKind.Partition, Offset = 0, Length = rawDiskSize, TypeName = "Whole disk" };
                    areas.Add(area);
                }
                if (area is null) continue;
                area.VolumePath = volume;
                foreach (var path in DiskTestNative.VolumePaths(volume))
                {
                    if (path.Length == 3 && path[1] == ':') area.Letter ??= path[..2].ToUpperInvariant();
                    else area.MountPoints.Add(path);
                }
                var (fs, label) = DiskTestNative.VolumeInformation(volume);
                area.WindowsFs = fs;
                area.Label = label;
            }
        }
    }

    /// <summary>Numbers of the physical disks a folder lies on; null when Windows does not say it (a network folder)</summary>
    public static IReadOnlyList<int>? DisksOf(string folder)
    {
        if (!OperatingSystem.IsWindows()) return null;
        var path = folder.TrimEnd('\\') + "\\";
        string? volume = null;
        int longest = 0; // a volume can be mounted in a folder of another one
        foreach (var v in SafeVolumeNames())
            foreach (var at in DiskTestNative.VolumePaths(v))
                if (at.Length > longest && path.StartsWith(at, StringComparison.OrdinalIgnoreCase)) (volume, longest) = (v, at.Length);
        if (volume is null) return null;
        using var h = DiskTestNative.Open(volume.TrimEnd('\\'), 0);
        if (h.IsInvalid || DiskTestNative.Query(h, DiskTestNative.IOCTL_VOLUME_GET_VOLUME_DISK_EXTENTS, initial: 256) is not { Length: >= 32 } ext) return null;
        var disks = new List<int>();
        for (int i = 0; i < BinaryPrimitives.ReadInt32LittleEndian(ext) && 8 + (i + 1) * 24 <= ext.Length; i++)
            disks.Add(BinaryPrimitives.ReadInt32LittleEndian(ext.AsSpan(8 + i * 24)));
        return disks;
    }

    private static List<string> SafeVolumeNames()
    {
        try { return DiskTestNative.VolumeNames(); }
        catch (Exception ex) { Log.Write("Volume enumeration: " + ex.Message); return new List<string>(); }
    }

    /// <summary>First <see cref="FileSystemProbe.HeadBytes"/> of a partition, or null when unreadable</summary>
    private static byte[]? ReadHead(Microsoft.Win32.SafeHandles.SafeFileHandle h, long offset, DiskInfo disk)
    {
        int len = (int)Math.Min(FileSystemProbe.HeadBytes, Math.Max(0, disk.Size - offset));
        int sector = Math.Max(512, disk.LogicalSectorSize);
        len = len / sector * sector;
        if (len < 512) return null;
        var buf = new byte[len];
        try
        {
            int got = 0;
            while (got < len)
            {
                int r = RandomAccess.Read(h, buf.AsSpan(got), offset + got);
                if (r <= 0) break;
                got += r;
            }
            return got >= 512 ? (got == len ? buf : buf.AsSpan(0, got).ToArray()) : null;
        }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
    }

    private static string DescriptorString(byte[] d, int offset)
    {
        if (offset <= 0 || offset >= d.Length) return "";
        int end = Array.IndexOf(d, (byte)0, offset);
        if (end < 0) end = d.Length;
        return Encoding.ASCII.GetString(d, offset, end - offset).Trim();
    }

    public static string BusName(int bus) => bus switch
    {
        1 => "SCSI", 2 => "ATAPI", 3 => "ATA", 4 => "FireWire", 6 => "Fibre Channel", 7 => "USB", 8 => "RAID", 9 => "iSCSI",
        10 => "SAS", 11 => "SATA", 12 => "SD", 13 => "MMC", 14 => "Virtual", 15 => "Virtual (VHD)", 16 => "Storage Spaces",
        17 => "NVMe", 18 => "SCM", 19 => "UFS", _ => "",
    };
}
