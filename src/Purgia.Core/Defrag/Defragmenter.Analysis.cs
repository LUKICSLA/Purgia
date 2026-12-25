using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using Purgia.Core.IO;
using Purgia.Core.Util;

namespace Purgia.Core.Defrag;

public static partial class Defragmenter
{
    // ------------------------------------------------------------------ SSD?

    /// <summary>true = SSD, false = HDD, null = unknown</summary>
    public static bool? IsSsd(string drive)
    {
        if (!OperatingSystem.IsWindows()) return null;
        using var h = Native.CreateFile(@"\\.\" + drive[..2], 0, 3, IntPtr.Zero, 3, 0, IntPtr.Zero);
        if (h.IsInvalid) return null;
        var query = new Native.STORAGE_PROPERTY_QUERY { PropertyId = 7, QueryType = 0 }; // StorageDeviceSeekPenaltyProperty
        int size = Marshal.SizeOf<Native.DEVICE_SEEK_PENALTY_DESCRIPTOR>();
        var buf = Marshal.AllocHGlobal(size);
        try
        {
            if (!Native.DeviceIoControl(h, Native.IOCTL_STORAGE_QUERY_PROPERTY, ref query, Marshal.SizeOf(query), buf, size, out _, IntPtr.Zero))
                return null;
            var d = Marshal.PtrToStructure<Native.DEVICE_SEEK_PENALTY_DESCRIPTOR>(buf);
            return !d.IncursSeekPenalty;
        }
        finally { Marshal.FreeHGlobal(buf); }
    }

    // ------------------------------------------------------------------ file fragments

    /// <summary>File extents; resident files have none</summary>
    public static List<Extent> GetExtents(string path)
    {
        using var h = OpenFile(path);
        if (h.IsInvalid) throw new Win32Exception(Marshal.GetLastWin32Error());
        return GetExtents(h);
    }

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, (bool Fat, long AskedAt)> FatDrives = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>FAT, FAT32 or exFAT (not NTFS). Remembered only for a moment: another stick can get the same letter</summary>
    public static bool IsFatFamily(string drive)
    {
        var letter = drive[..2];
        long now = Environment.TickCount64;
        if (FatDrives.TryGetValue(letter, out var known) && now - known.AskedAt < 2000) return known.Fat;
        bool fat;
        try { fat = new DriveInfo(letter).DriveFormat is "FAT" or "FAT32" or "exFAT"; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { return false; }
        FatDrives[letter] = (fat, now);
        return fat;
    }

    /// <summary>File systems the defragmenter can work on</summary>
    public static bool IsSupportedFormat(string format) => format is "NTFS" or "FAT" or "FAT32" or "exFAT";

    /// <summary>NTFS moves clusters through an attribute-only handle (also of files other apps keep open); FAT and exFAT need read access</summary>
    private static SafeFileHandle OpenFile(string path)
    {
        var drive = System.IO.Path.GetPathRoot(System.IO.Path.GetFullPath(path)) ?? "";
        uint access = drive.Length >= 2 && IsFatFamily(drive) ? Native.GENERIC_READ : Native.FILE_READ_ATTRIBUTES | Native.SYNCHRONIZE;
        return Native.CreateFile(path, access, 7, IntPtr.Zero, 3, 0, IntPtr.Zero);
    }

    private static List<Extent> GetExtents(SafeFileHandle h)
    {
        var list = new List<Extent>();
        long startVcn = 0;
        int outSize = 64 * 1024;
        var outBuf = Marshal.AllocHGlobal(outSize);
        try
        {
            while (true)
            {
                bool ok = Native.DeviceIoControl(h, Native.FSCTL_GET_RETRIEVAL_POINTERS, ref startVcn, 8, outBuf, outSize, out _, IntPtr.Zero);
                int err = ok ? 0 : Marshal.GetLastWin32Error();
                if (!ok && err != Native.ERROR_MORE_DATA)
                {
                    if (err == Native.ERROR_HANDLE_EOF) return list; // resident / empty file
                    throw new Win32Exception(err);
                }
                int count = Marshal.ReadInt32(outBuf);
                long vcn = Marshal.ReadInt64(outBuf, 8);
                for (int i = 0; i < count; i++)
                {
                    long next = Marshal.ReadInt64(outBuf, 16 + i * 16);
                    long lcn = Marshal.ReadInt64(outBuf, 24 + i * 16);
                    list.Add(new Extent(vcn, lcn, next - vcn));
                    vcn = next;
                }
                if (ok) return list;
                startVcn = vcn;
            }
        }
        finally { Marshal.FreeHGlobal(outBuf); }
    }

    /// <summary>Fragment count; adjacent extents merge, sparse are skipped</summary>
    public static int CountFragments(IReadOnlyList<Extent> extents)
    {
        int frags = 0;
        long expectedLcn = long.MinValue;
        foreach (var e in extents)
        {
            if (e.Lcn < 0) continue;
            if (e.Lcn != expectedLcn) frags++;
            expectedLcn = e.Lcn + e.Length;
        }
        return frags;
    }

    /// <summary>Finds the most fragmented files in a folder</summary>
    public static FragmentationReport Analyze(string root, long minSize, int top, IProgress<string>? progress, CancellationToken ct)
    {
        LiveLog.Section($"Fragmentation analysis: {root}");
        var all = new List<FragmentedFile>();
        long checkedFiles = 0, fragmented = 0, totalFrags = 0;

        // the file table knows the fragments of every file, so only the fragmented ones are opened
        if (OpenTable(root, progress, ct) is { } table)
        {
            foreach (var n in FilesOnce(table, minSize, ct))
            {
                int known = table.Index.Layout(n).Fragments;
                checkedFiles++;
                totalFrags += Math.Max(1, known);
                if (known < 2) continue;
                var path = table.Index.PathOf(n);
                progress?.Report(path);
                List<Extent> extents;
                try { extents = GetExtents(path); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Win32Exception) { continue; }
                int now = CountFragments(extents);
                if (now < 2) continue;
                fragmented++;
                all.Add(new FragmentedFile { Path = path, Size = table.Index.Size(n), Fragments = now, Extents = extents });
                if (now >= 50) LiveLog.Warn($"{now} fragments · {path}");
            }
        }
        else
        {
            foreach (var f in SafeWalker.EnumerateFiles(root, "*", true, ct, d => { progress?.Report(d); LiveLog.Scan(d); }))
            {
                if (f.Length < minSize) continue;
                List<Extent> ext;
                try { ext = GetExtents(f.Path); }
                catch { continue; }
                checkedFiles++;
                int frags = CountFragments(ext);
                totalFrags += Math.Max(1, frags);
                if (frags < 2) continue;
                fragmented++;
                all.Add(new FragmentedFile { Path = f.Path, Size = f.Length, Fragments = frags, Extents = ext });
                if (frags >= 50) LiveLog.Warn($"{frags} fragments · {f.Path}");
            }
        }
        var result = all.OrderByDescending(x => x.Fragments).ThenByDescending(x => x.Size).Take(top).ToList();
        LiveLog.Done($"Checked {checkedFiles:N0} files, {fragmented:N0} fragmented");
        return new FragmentationReport { Files = result, FilesChecked = checkedFiles, FragmentedFiles = fragmented, TotalFragments = totalFrags };
    }

    private static (MftIndex Index, int Folder)? OpenTable(string root, IProgress<string>? progress, CancellationToken ct) =>
        MftIndex.TryOpen(root, out int folder, (done, all) => progress?.Report(MftIndex.Status(done, all)), ct, withLayout: true) is { } index ? (index, folder) : null;

    /// <summary>Files of the table, a hard-linked one only once (all its names are the same clusters)</summary>
    private static IEnumerable<int> FilesOnce((MftIndex Index, int Folder) table, long minSize, CancellationToken ct)
    {
        var seen = new HashSet<int>();
        foreach (var n in table.Index.Names(table.Folder, n => table.Index.Size(n) >= minSize, (_, path) => !ScanTuning.IsSkipped(path), ct))
            if (seen.Add(table.Index.Record(n))) yield return n;
    }

    /// <summary>Movable files of the drive with their place, for the planners; the place is checked again before a file is moved</summary>
    private static IEnumerable<(string Path, long Start, long Clusters, long End)> PlacedFiles(string drive, long minBytes, long maxBytes,
        IProgress<string>? progress, CancellationToken ct)
    {
        const FileAttributes skip = FileAttributes.Compressed | FileAttributes.SparseFile | FileAttributes.Encrypted;
        if (OpenTable(drive + "\\", progress, ct) is { } table)
        {
            foreach (var n in FilesOnce(table, minBytes, ct))
            {
                var at = table.Index.Layout(n);
                if ((table.Index.Attributes(n) & skip) != 0 || table.Index.Size(n) > maxBytes || at.Clusters == 0) continue;
                yield return (table.Index.PathOf(n), at.Start, at.Clusters, at.End);
            }
            yield break;
        }
        foreach (var f in SafeWalker.EnumerateFiles(drive + "\\", "*", true, ct, d => progress?.Report(d)))
        {
            if ((f.Attributes & skip) != 0 || f.Length < minBytes || f.Length > maxBytes) continue;
            List<Extent> ext;
            try { ext = GetExtents(f.Path).Where(e => e.Lcn >= 0).ToList(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Win32Exception) { continue; }
            if (ext.Count > 0) yield return (f.Path, ext.Min(e => e.Lcn), ext.Sum(e => e.Length), ext.Max(e => e.Lcn + e.Length));
        }
    }

    // ------------------------------------------------------------------ disk map

    private static SafeFileHandle OpenVolume(string drive, uint access)
    {
        var h = Native.CreateFile(@"\\.\" + drive[..2], access, 3, IntPtr.Zero, 3, 0, IntPtr.Zero);
        if (h.IsInvalid)
        {
            int err = Marshal.GetLastWin32Error();
            h.Dispose();
            throw err == 5
                ? new UnauthorizedAccessException("Purgia must run as administrator to access the volume.")
                : new Win32Exception(err);
        }
        return h;
    }

    /// <summary>Volume allocation bitmap (1 bit per cluster)</summary>
    public static (byte[] Bits, long Clusters) ReadVolumeBitmap(string drive)
    {
        using var vol = OpenVolume(drive, Native.GENERIC_READ);
        var ms = new MemoryStream();
        long startLcn = 0, total = 0;
        int outSize = 1 << 20;
        var outBuf = Marshal.AllocHGlobal(outSize);
        try
        {
            while (true)
            {
                bool ok = Native.DeviceIoControl(vol, Native.FSCTL_GET_VOLUME_BITMAP, ref startLcn, 8, outBuf, outSize, out int returned, IntPtr.Zero);
                int err = ok ? 0 : Marshal.GetLastWin32Error();
                if (!ok && err != Native.ERROR_MORE_DATA) throw new Win32Exception(err);
                long first = Marshal.ReadInt64(outBuf);
                long size = Marshal.ReadInt64(outBuf, 8); // number of clusters from first to the end
                if (total == 0) total = first + size;
                int bytes = returned - 16;
                var chunk = new byte[bytes];
                Marshal.Copy(outBuf + 16, chunk, 0, bytes);
                ms.Write(chunk);
                if (ok) break;
                startLcn = first + (long)bytes * 8;
            }
        }
        finally { Marshal.FreeHGlobal(outBuf); }
        return (ms.ToArray(), total);
    }

    public static VolumeMap BuildMap(string drive, int cells)
    {
        var (bits, clusters) = ReadVolumeBitmap(drive);
        var di = new DriveInfo(drive[..2]);
        long perCell = Math.Max(1, (clusters + cells - 1) / cells);
        var used = new double[cells];
        long free = 0;
        for (int c = 0; c < cells; c++)
        {
            long from = c * perCell, to = Math.Min(clusters, from + perCell);
            if (from >= to) { used[c] = -1; continue; }
            long u = CountUsed(bits, from, to);
            used[c] = (double)u / (to - from);
            free += (to - from) - u;
        }
        int clusterSize = clusters > 0 ? (int)Math.Max(512, di.TotalSize / clusters) : 4096;
        return new VolumeMap { TotalClusters = clusters, ClusterSize = clusterSize, ClustersPerCell = perCell, Used = used, FreeClusters = free };
    }

    /// <summary>Allocated clusters in [from, to)</summary>
    public static long CountUsed(byte[] bits, long from, long to)
    {
        long u = 0, l = from;
        while (l < to && (l & 7) != 0) { if ((bits[l >> 3] & (1 << (int)(l & 7))) != 0) u++; l++; }
        while (l + 8 <= to) { u += System.Numerics.BitOperations.PopCount(bits[l >> 3]); l += 8; }
        while (l < to) { if ((bits[l >> 3] & (1 << (int)(l & 7))) != 0) u++; l++; }
        return u;
    }
}
