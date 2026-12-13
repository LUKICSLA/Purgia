using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;
using Purgia.Core.Util;

namespace Purgia.Core.DiskTest;

public enum Impact
{
    /// <summary>No data lives there (unallocated, free space, page file)</summary>
    None,
    /// <summary>A file is damaged</summary>
    File,
    /// <summary>File system structures – can make a whole partition unreadable</summary>
    Metadata,
    /// <summary>The file system cannot be read from Windows – only the location is known</summary>
    Unknown,
}

/// <summary>What lies on a bad sector</summary>
public sealed record AffectedItem(long DiskOffset, long Length, DiskArea? Area, Impact Impact, string Location, string What, string? Hint = null);

/// <summary>Turns bad disk sectors into partitions, clusters and file names – for every file system Windows can mount,
/// with block numbers and repair hints for the others (ext4, Btrfs, XFS, APFS…)</summary>
public static class BadSectorMapper
{
    private const int MaxClustersPerRun = 4096;

    public static List<AffectedItem> Map(DiskMap map, IReadOnlyList<BadSector> bad, IProgress<string>? progress, CancellationToken ct)
    {
        var result = new List<AffectedItem>();
        foreach (var group in bad.GroupBy(b => map.Find(b.Offset)))
        {
            ct.ThrowIfCancellationRequested();
            var area = group.Key;
            var runs = group.ToList();
            if (area is null)
            {
                result.AddRange(runs.Select(r => new AffectedItem(r.Offset, r.Length, null, Impact.Unknown, "Outside the disk layout", "–")));
                continue;
            }
            switch (area.Kind)
            {
                case AreaKind.Unallocated:
                    result.AddRange(runs.Select(r => new AffectedItem(r.Offset, r.Length, area, Impact.None, "Unallocated space", "No data is stored here")));
                    break;
                case AreaKind.PartitionTable:
                    result.AddRange(runs.Select(r => new AffectedItem(r.Offset, r.Length, area, r.Offset < 34 * 4096 ? Impact.Metadata : Impact.None,
                        "Partition table area", r.Offset < 34 * 4096 ? "MBR / GPT – the partition table itself" : "Reserved space",
                        r.Offset < 34 * 4096 ? "Damage here can make the whole disk unreadable – back up its data now." : null)));
                    break;
                default:
                    progress?.Report($"Finding affected files in {area.Describe()}…");
                    result.AddRange(MapPartition(area, runs, progress, ct));
                    break;
            }
        }
        return result.OrderBy(r => r.DiskOffset).ToList();
    }

    private static IEnumerable<AffectedItem> MapPartition(DiskArea area, List<BadSector> runs, IProgress<string>? progress, CancellationToken ct)
    {
        string location = area.Describe();
        // a mounted volume reports its real file system (an unlocked BitLocker volume is NTFS inside)
        string fs = area.VolumePath is not null && area.WindowsFs is not null ? area.WindowsFs : area.Fs?.Name ?? "";
        bool mounted = area.VolumePath is not null && OperatingSystem.IsWindows();

        if (mounted && fs is "NTFS" or "ReFS" or "FAT" or "FAT12" or "FAT16" or "FAT32" or "exFAT")
        {
            List<AffectedItem>? items = null;
            try { items = MapMountedVolume(area, fs, runs, progress, ct); }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                Log.Write($"Bad sector mapping on {location}: {ex.Message}");
                LiveLog.Warn($"Affected files on {location} could not be determined: {ex.Message}");
            }
            if (items is not null) return items;
        }

        // not mounted or not a Windows file system: block numbers and the tool to use there
        int bs = area.Fs?.BlockSize > 0 ? area.Fs.BlockSize : 4096;
        return runs.Select(r =>
        {
            long rel = r.Offset - area.Offset;
            long block = rel / bs;
            string what = fs.Length == 0 ? $"Offset {ByteSize.Format(rel)} in the partition" : $"{fs} block {block:N0} (block size {ByteSize.Format(bs)})";
            return new AffectedItem(r.Offset, r.Length, area, Impact.Unknown, location, what, ForeignHint(area, fs, block));
        }).ToList();
    }

    /// <summary>How to find the file on a file system Windows cannot read</summary>
    public static string? ForeignHint(DiskArea area, string fs, long block) => fs switch
    {
        "ext2" or "ext3" or "ext4" => $"In Linux: sudo debugfs -R \"icheck {block}\" /dev/<partition> gives the inode, then debugfs -R \"ncheck <inode>\" the file name. e2fsck -c marks bad blocks.",
        "Btrfs" => "In Linux: btrfs scrub start <mount point> lists damaged files in the kernel log (dmesg); restore them from a backup.",
        "XFS" => "In Linux: xfs_repair -n /dev/<partition> checks the file system; damaged files show up as I/O errors when read.",
        "APFS" or "HFS+" or "HFSX" => "On a Mac: Disk Utility › First Aid, or fsck_apfs / fsck_hfs -fy in Terminal.",
        "LUKS" or "LVM2" or "Linux RAID" => "Encrypted or a volume container – open it in Linux and check the file system inside.",
        "BitLocker" => "Encrypted with BitLocker – unlock the drive in Windows and run the mapping again to see the affected files.",
        "Linux swap" => "Swap space – no files are stored here; recreate it with mkswap -c to skip the bad blocks.",
        "NTFS" or "FAT12" or "FAT16" or "FAT32" or "exFAT" or "ReFS" => "The partition has no drive letter – assign one in Disk Management and run the mapping again.",
        _ when area.Fs is null => "The file system was not recognized – data recovery software can read the partition sector by sector.",
        _ => null,
    };

    // ------------------------------------------------------------------ mounted Windows volumes

    private static List<AffectedItem> MapMountedVolume(DiskArea area, string fs, List<BadSector> runs, IProgress<string>? progress, CancellationToken ct)
    {
        string root = area.Letter is { } l ? l + "\\" : area.VolumePath!;
        string location = area.Describe();
        if (!DiskTestNative.ClusterSize(root, out int clusterSize)) throw DiskTestNative.LastError();

        // where cluster 0 of the volume's cluster numbering lies inside the partition
        long dataOffset = fs is "FAT" or "FAT12" or "FAT16" or "FAT32" or "exFAT" ? area.Fs?.DataOffset ?? 0 : 0;
        if (dataOffset == 0 && fs is not ("NTFS" or "ReFS"))
            throw new InvalidOperationException("The FAT layout could not be read (administrator rights are needed).");

        using var volume = DiskTestNative.Open(area.VolumePath!.TrimEnd('\\'), DiskTestNative.GENERIC_READ);
        if (volume.IsInvalid) throw DiskTestNative.LastError();

        // every bad cluster, remembering its run
        var clusters = new SortedDictionary<long, BadSector>();
        var items = new List<AffectedItem>();
        foreach (var r in runs)
        {
            long rel = r.Offset - area.Offset;
            if (rel < dataOffset)
            {
                items.Add(new AffectedItem(r.Offset, r.Length, area, Impact.Metadata, location,
                    $"{fs} boot sector / allocation table", "Run chkdsk /r – a damaged allocation table can lose many files at once."));
                continue;
            }
            long first = (rel - dataOffset) / clusterSize;
            long last = (rel + r.Length - 1 - dataOffset) / clusterSize;
            for (long c = first; c <= last && c - first < MaxClustersPerRun; c++) clusters.TryAdd(c, r);
        }
        if (clusters.Count == 0) return items;

        var owners = new Dictionary<long, (string What, Impact Impact)>();
        if (fs == "NTFS" && LookupNtfs(volume, root, clusters.Keys.ToList(), owners, ct)) { }
        else WalkFiles(root, clusterSize, clusters.Keys.ToList(), owners, progress, ct);

        // clusters nobody claimed: free space or file system metadata
        foreach (var (cluster, run) in clusters)
        {
            if (owners.ContainsKey(cluster)) continue;
            bool? used = IsClusterUsed(volume, cluster);
            owners[cluster] = used == false
                ? ("Free space – no file affected", Impact.None)
                : ($"{fs} metadata or a directory", Impact.Metadata);
        }

        // one row per run and owner (a file spread over many bad clusters is listed once per run)
        foreach (var g in clusters.GroupBy(kv => (kv.Value, owners[kv.Key])))
        {
            var run = g.Key.Value;
            var (what, impact) = g.Key.Item2;
            string? hint = impact switch
            {
                Impact.File => "Restore the file from a backup or a previous version; chkdsk /r moves readable parts away from the bad sector.",
                Impact.Metadata => "Run chkdsk /r to mark the sectors as bad and repair the file system.",
                _ => null,
            };
            items.Add(new AffectedItem(run.Offset, run.Length, area, impact, location, what, hint));
        }
        return items;
    }

    /// <summary>FSCTL_LOOKUP_STREAM_FROM_CLUSTER – NTFS names the files on given clusters directly</summary>
    private static bool LookupNtfs(SafeFileHandle volume, string root, List<long> clusters, Dictionary<long, (string, Impact)> owners, CancellationToken ct)
    {
        string prefix = root.TrimEnd('\\');
        for (int i = 0; i < clusters.Count; i += 256)
        {
            ct.ThrowIfCancellationRequested();
            var batch = clusters.Skip(i).Take(256).ToList();
            var input = new byte[8 + batch.Count * 8];
            BinaryPrimitives.WriteInt32LittleEndian(input.AsSpan(4), batch.Count);
            for (int k = 0; k < batch.Count; k++) BinaryPrimitives.WriteInt64LittleEndian(input.AsSpan(8 + k * 8), batch[k]);

            byte[]? output = null;
            for (int size = 64 * 1024; size <= 16 << 20; size *= 4)
            {
                var buf = new byte[size];
                if (DiskTestNative.DeviceIoControl(volume, DiskTestNative.FSCTL_LOOKUP_STREAM_FROM_CLUSTER, input, input.Length, buf, size, out _, IntPtr.Zero))
                {
                    output = buf;
                    break;
                }
                int err = Marshal.GetLastWin32Error();
                if (err is not (DiskTestNative.ERROR_MORE_DATA or DiskTestNative.ERROR_INSUFFICIENT_BUFFER))
                {
                    if (i == 0) return false; // not supported - walk the files instead
                    throw new System.ComponentModel.Win32Exception(err);
                }
            }
            if (output is null) return false;
            foreach (var (cluster, name, flags) in ParseLookupOutput(output))
            {
                if (owners.ContainsKey(cluster)) continue;
                owners[cluster] = Describe(prefix, name, flags);
            }
        }
        return true;
    }

    /// <summary>Entries of LOOKUP_STREAM_FROM_CLUSTER_OUTPUT: cluster, file name, flags</summary>
    public static List<(long Cluster, string Name, uint Flags)> ParseLookupOutput(ReadOnlySpan<byte> b)
    {
        var list = new List<(long, string, uint)>();
        if (b.Length < 12) return list;
        int offset = BinaryPrimitives.ReadInt32LittleEndian(b);
        int matches = BinaryPrimitives.ReadInt32LittleEndian(b[4..]);
        for (int i = 0; i < matches && offset > 0 && offset + 24 <= b.Length; i++)
        {
            var e = b[offset..];
            int next = BinaryPrimitives.ReadInt32LittleEndian(e);
            uint flags = BinaryPrimitives.ReadUInt32LittleEndian(e[4..]);
            long cluster = BinaryPrimitives.ReadInt64LittleEndian(e[16..]);
            var nameBytes = e[24..(next > 24 ? Math.Min(next, e.Length) : e.Length)];
            var name = Encoding.Unicode.GetString(nameBytes[..(nameBytes.Length & ~1)]);
            int nul = name.IndexOf('\0');
            if (nul >= 0) name = name[..nul];
            list.Add((cluster, name, flags));
            if (next <= 0) break;
            offset += next;
        }
        return list;
    }

    private static (string, Impact) Describe(string prefix, string name, uint flags)
    {
        // "\folder\file.txt::$DATA", "\$Mft::$DATA", "\file.txt:stream:$DATA"
        var clean = name.EndsWith("::$DATA", StringComparison.OrdinalIgnoreCase) ? name[..^7] : name;
        if (clean.EndsWith(":$DATA", StringComparison.OrdinalIgnoreCase)) clean = clean[..^6];
        if ((flags & 0x1) != 0) return ($"Page file ({prefix}{clean}) – rebuilt on restart, no data lost", Impact.None);
        if ((flags & 0x4) != 0 || clean.StartsWith("\\$")) return ($"NTFS system file {clean}", Impact.Metadata);
        uint attr = flags & 0xFF000000;
        if (attr == 0x02000000) return ($"Folder index {prefix}{clean}", Impact.Metadata);
        return ($"{prefix}{clean}", Impact.File);
    }

    /// <summary>FAT, exFAT, ReFS: asks every file and folder for its clusters</summary>
    private static void WalkFiles(string root, int clusterSize, List<long> clusters, Dictionary<long, (string, Impact)> owners, IProgress<string>? progress, CancellationToken ct)
    {
        var sorted = clusters.ToArray();
        Array.Sort(sorted);
        int remaining = sorted.Length;
        var options = new EnumerationOptions
        {
            RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint,
            ReturnSpecialDirectories = false,
        };
        long seen = 0;
        foreach (var path in Directory.EnumerateFileSystemEntries(root, "*", options))
        {
            ct.ThrowIfCancellationRequested();
            if ((++seen & 1023) == 0) progress?.Report($"Checked {seen:N0} files · {path}");
            List<(long Lcn, long Length)> extents;
            try { extents = Extents(path); }
            catch { continue; }
            foreach (var (lcn, length) in extents)
            {
                if (lcn < 0) continue;
                int idx = Array.BinarySearch(sorted, lcn);
                if (idx < 0) idx = ~idx;
                for (; idx < sorted.Length && sorted[idx] < lcn + length; idx++)
                {
                    if (owners.ContainsKey(sorted[idx])) continue;
                    bool dir = Directory.Exists(path);
                    owners[sorted[idx]] = (dir ? $"Folder {path}" : path, dir ? Impact.Metadata : Impact.File);
                    remaining--;
                }
            }
            if (remaining <= 0) return;
        }
    }

    private static List<(long Lcn, long Length)> Extents(string path)
    {
        var list = new List<(long, long)>();
        using var h = DiskTestNative.CreateFile(path, DiskTestNative.GENERIC_READ, 7, IntPtr.Zero, DiskTestNative.OPEN_EXISTING, 0x02000000 /* BACKUP_SEMANTICS for folders */, IntPtr.Zero);
        if (h.IsInvalid) return list;
        long vcn = 0;
        while (true)
        {
            var input = new byte[8];
            BinaryPrimitives.WriteInt64LittleEndian(input, vcn);
            var output = new byte[16 * 1024];
            bool ok = DiskTestNative.DeviceIoControl(h, 0x00090073 /* FSCTL_GET_RETRIEVAL_POINTERS */, input, 8, output, output.Length, out _, IntPtr.Zero);
            int err = ok ? 0 : Marshal.GetLastWin32Error();
            if (!ok && err != DiskTestNative.ERROR_MORE_DATA) return list; // resident / empty
            int count = BinaryPrimitives.ReadInt32LittleEndian(output);
            long current = BinaryPrimitives.ReadInt64LittleEndian(output.AsSpan(8));
            for (int i = 0; i < count; i++)
            {
                long next = BinaryPrimitives.ReadInt64LittleEndian(output.AsSpan(16 + i * 16));
                long lcn = BinaryPrimitives.ReadInt64LittleEndian(output.AsSpan(24 + i * 16));
                list.Add((lcn, next - current));
                current = next;
            }
            if (ok || count == 0) return list;
            vcn = current;
        }
    }

    /// <summary>One bit of the volume bitmap; null = unknown</summary>
    private static bool? IsClusterUsed(SafeFileHandle volume, long cluster)
    {
        var input = new byte[8];
        BinaryPrimitives.WriteInt64LittleEndian(input, cluster);
        var output = new byte[64];
        bool ok = DiskTestNative.DeviceIoControl(volume, DiskTestNative.FSCTL_GET_VOLUME_BITMAP, input, 8, output, output.Length, out _, IntPtr.Zero);
        if (!ok && Marshal.GetLastWin32Error() != DiskTestNative.ERROR_MORE_DATA) return null;
        long startLcn = BinaryPrimitives.ReadInt64LittleEndian(output);
        long bitmapSize = BinaryPrimitives.ReadInt64LittleEndian(output.AsSpan(8));
        long bit = cluster - startLcn;
        if (bit < 0 || bit >= bitmapSize || bit >= (output.Length - 16) * 8) return null;
        return (output[16 + bit / 8] & (1 << (int)(bit % 8))) != 0;
    }
}
