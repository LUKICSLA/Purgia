using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using Purgia.Core.IO;
using Purgia.Core.Util;

namespace Purgia.Core.Defrag;

public readonly record struct Extent(long Vcn, long Lcn, long Length);

public sealed class FragmentedFile
{
    public required string Path { get; init; }
    public long Size { get; init; }
    public int Fragments { get; set; }
    public List<Extent> Extents { get; set; } = new();
}

public sealed class FragmentationReport
{
    public List<FragmentedFile> Files { get; init; } = new();
    public long FilesChecked { get; init; }
    public long FragmentedFiles { get; init; }
    public long TotalFragments { get; init; }
}

/// <summary>Volume allocation bitmap condensed into map cells</summary>
public sealed class VolumeMap
{
    public long TotalClusters { get; init; }
    public int ClusterSize { get; init; }
    public long ClustersPerCell { get; init; }
    /// <summary>Share of allocated clusters in each cell (0 - 1)</summary>
    public double[] Used { get; init; } = Array.Empty<double>();
    public long FreeClusters { get; init; }
}

/// <summary>Defragmentation via the Windows FSCTL API (safe on power loss); SSDs only get TRIM</summary>
public static class Defragmenter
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
        using var h = Native.CreateFile(path, Native.FILE_READ_ATTRIBUTES, 7, IntPtr.Zero, 3, 0, IntPtr.Zero);
        if (h.IsInvalid) throw new Win32Exception(Marshal.GetLastWin32Error());
        return GetExtents(h);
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
        var result = all.OrderByDescending(x => x.Fragments).ThenByDescending(x => x.Size).Take(top).ToList();
        LiveLog.Done($"Checked {checkedFiles:N0} files, {fragmented:N0} fragmented");
        return new FragmentationReport { Files = result, FilesChecked = checkedFiles, FragmentedFiles = fragmented, TotalFragments = totalFrags };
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

    // ------------------------------------------------------------------ file defragmentation

    /// <summary>Moves the file into one free region; returns fragments after (admin)</summary>
    public static int DefragmentFile(string path, CancellationToken ct)
    {
        string drive = System.IO.Path.GetPathRoot(System.IO.Path.GetFullPath(path))![..2];
        var attrs = File.GetAttributes(path);
        if ((attrs & (FileAttributes.Compressed | FileAttributes.SparseFile | FileAttributes.Encrypted)) != 0)
            throw new NotSupportedException("Compressed, sparse and encrypted files are skipped – NTFS can only move them in special blocks.");

        EnableManageVolumePrivilege();
        using var file = Native.CreateFile(path, Native.FILE_READ_ATTRIBUTES | Native.SYNCHRONIZE, 7, IntPtr.Zero, 3, 0, IntPtr.Zero);
        if (file.IsInvalid) throw new Win32Exception(Marshal.GetLastWin32Error());

        var extents = GetExtents(file).Where(e => e.Lcn >= 0).ToList();
        if (CountFragments(extents) < 2) return CountFragments(extents);
        long needed = extents.Sum(e => e.Length);

        using var vol = OpenVolume(drive, Native.GENERIC_READ);
        var (bits, clusters) = ReadVolumeBitmap(drive);
        // never target the MFT zone - NTFS refuses data there
        var masked = (byte[])bits.Clone();
        if (GetMftZone(vol) is { } zone)
            for (long c = Math.Max(0, zone.Start); c < Math.Min(clusters, zone.End); c++) masked[c >> 3] |= (byte)(1 << (int)(c & 7));

        int lastError = 0;
        long searchFrom = 0;
        for (int attempt = 0; attempt < 8; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            long target = FindFreeRun(masked, clusters, needed, searchFrom);
            if (target < 0 && searchFrom > 0) target = FindFreeRun(masked, clusters, needed, 0);
            if (target < 0) throw new IOException($"There is no contiguous free space of {needed:N0} clusters on the drive for this file.");

            bool ok = true;
            long offset = 0;
            foreach (var e in extents)
            {
                var move = new Native.MOVE_FILE_DATA
                {
                    FileHandle = file.DangerousGetHandle(), StartingVcn = e.Vcn,
                    StartingLcn = target + offset, ClusterCount = (uint)e.Length,
                };
                if (!Native.DeviceIoControl(vol, Native.FSCTL_MOVE_FILE, ref move, Marshal.SizeOf(move), IntPtr.Zero, 0, out _, IntPtr.Zero))
                {
                    lastError = Marshal.GetLastWin32Error();
                    ok = false;
                    break;
                }
                offset += e.Length;
            }
            extents = GetExtents(file).Where(e => e.Lcn >= 0).ToList();
            if (ok || CountFragments(extents) < 2) break;

            // region refused - exclude it and try the next
            for (long c = target; c < target + needed && c < clusters; c++) masked[c >> 3] |= (byte)(1 << (int)(c & 7));
            searchFrom = target + needed;
        }

        int after = CountFragments(extents);
        Log.Write($"DEFRAG {path} -> {after} fragments" + (lastError != 0 ? $" (last error {lastError})" : ""));
        if (after > 1 && lastError != 0)
            throw new IOException($"Windows refused to move the file: {new Win32Exception(lastError).Message} (code {lastError}).");
        return after;
    }

    /// <summary>NTFS MFT zone, or null</summary>
    private static (long Start, long End)? GetMftZone(SafeFileHandle vol)
    {
        var buf = Marshal.AllocHGlobal(256);
        try
        {
            if (!Native.DeviceIoControl(vol, Native.FSCTL_GET_NTFS_VOLUME_DATA, IntPtr.Zero, 0, buf, 256, out int n, IntPtr.Zero) || n < 96)
                return null;
            return (Marshal.ReadInt64(buf, 80), Marshal.ReadInt64(buf, 88));
        }
        finally { Marshal.FreeHGlobal(buf); }
    }

    private static bool _privilegeEnabled;

    /// <summary>Enables SeManageVolumePrivilege (needed to move clusters)</summary>
    internal static void EnableManageVolumePrivilege()
    {
        if (_privilegeEnabled || !OperatingSystem.IsWindows()) return;
        if (!Native.OpenProcessToken(Native.GetCurrentProcess(), 0x0020 | 0x0008, out var token)) return; // ADJUST_PRIVILEGES | QUERY
        try
        {
            if (!Native.LookupPrivilegeValue(null, "SeManageVolumePrivilege", out long luid)) return;
            var tp = new Native.TOKEN_PRIVILEGES { PrivilegeCount = 1, Luid = luid, Attributes = 0x00000002 }; // SE_PRIVILEGE_ENABLED
            _privilegeEnabled = Native.AdjustTokenPrivileges(token, false, ref tp, 0, IntPtr.Zero, IntPtr.Zero) && Marshal.GetLastWin32Error() == 0;
        }
        finally { Native.CloseHandle(token); }
    }

    /// <summary>Target clusters were taken by another file</summary>
    public sealed class ClustersInUseException(string message) : IOException(message);

    /// <summary>Overwrites free clusters: a temp file is moved onto them (FSCTL_MOVE_FILE) and zeroed (admin)</summary>
    public static void OverwriteFreeClusters(string drive, long lcn, long count, int clusterSize, CancellationToken ct)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        drive = drive[..2];
        var (bits, clusters) = ReadVolumeBitmap(drive);
        if (AnyUsed(bits, clusters, lcn, count))
            throw new ClustersInUseException("Some clusters are already used by another file – that part is already overwritten.");

        EnableManageVolumePrivilege();
        var (fs, tmp) = CreateWipeFile(drive, count * clusterSize);
        try
        {
            using (fs)
            {
                var extents = GetExtents(fs.SafeFileHandle).Where(e => e.Lcn >= 0).ToList();
                if (extents.Sum(e => e.Length) < count) throw new IOException("The temporary file was not allocated on the disk.");

                if (!IsAt(extents, lcn, count))
                {
                    using var vol = OpenVolume(drive, Native.GENERIC_READ);
                    // the temp file may already sit in the target - move it away first
                    if (extents.Any(e => e.Lcn < lcn + count && e.Lcn + e.Length > lcn))
                    {
                        (bits, clusters) = ReadVolumeBitmap(drive);
                        var masked = (byte[])bits.Clone();
                        for (long c = lcn; c < lcn + count && c < clusters; c++) masked[c >> 3] |= (byte)(1 << (int)(c & 7));
                        long away = FindFreeRun(masked, clusters, count);
                        if (away < 0) throw new IOException("There is not enough free space on the drive to overwrite this file.");
                        MoveAll(vol, fs.SafeFileHandle, extents, away, count, drive, lcn, ct);
                        extents = GetExtents(fs.SafeFileHandle).Where(e => e.Lcn >= 0).ToList();
                    }
                    MoveAll(vol, fs.SafeFileHandle, extents, lcn, count, drive, lcn, ct);
                    extents = GetExtents(fs.SafeFileHandle).Where(e => e.Lcn >= 0).ToList();
                    if (!IsAt(extents, lcn, count)) throw new IOException("The temporary file did not land on the target clusters.");
                }

                // overwrite again in place
                var zeros = new byte[1 << 20];
                fs.Position = 0;
                for (long done = 0; done < count * clusterSize; done += zeros.Length)
                    fs.Write(zeros, 0, (int)Math.Min(zeros.Length, count * clusterSize - done));
                fs.Flush(true);
            }
            Log.Write($"WIPE {drive} clusters {lcn}+{count}");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Log.Write($"WIPE FAILED {drive} clusters {lcn}+{count}: {ex.Message}");
            throw;
        }
        finally
        {
            try { File.Delete(tmp); } catch { }
        }
    }

    private static bool AnyUsed(byte[] bits, long clusters, long lcn, long count)
    {
        for (long c = lcn; c < lcn + count; c++)
            if (c >= clusters || (bits[c >> 3] & (1 << (int)(c & 7))) != 0) return true;
        return false;
    }

    private static bool IsAt(List<Extent> extents, long lcn, long count) =>
        extents.Where(e => e.Vcn < count).All(e => e.Lcn == lcn + e.Vcn) && extents.Where(e => e.Vcn < count).Sum(e => Math.Min(e.Length, count - e.Vcn)) >= count;

    /// <summary>Moves the first <paramref name="count"/> clusters to <paramref name="target"/></summary>
    private static void MoveAll(SafeFileHandle vol, SafeFileHandle file, List<Extent> extents, long target, long count,
        string drive, long wipeLcn, CancellationToken ct)
    {
        foreach (var e in extents)
        {
            ct.ThrowIfCancellationRequested();
            long len = Math.Min(e.Length, count - e.Vcn);
            if (len <= 0) break;
            if (e.Lcn == target + e.Vcn) continue; // already in place
            var move = new Native.MOVE_FILE_DATA
            {
                FileHandle = file.DangerousGetHandle(), StartingVcn = e.Vcn, StartingLcn = target + e.Vcn, ClusterCount = (uint)len,
            };
            bool ok = false;
            int err = 0;
            for (int attempt = 0; attempt < 3 && !ok; attempt++)
            {
                if (attempt > 0) Thread.Sleep(400 * attempt); // freshly freed clusters are released after the next log checkpoint
                ok = Native.DeviceIoControl(vol, Native.FSCTL_MOVE_FILE, ref move, Marshal.SizeOf(move), IntPtr.Zero, 0, out _, IntPtr.Zero);
                if (!ok) err = Marshal.GetLastWin32Error();
            }
            if (ok) continue;
            if (target == wipeLcn)
            {
                var (bits, clusters) = ReadVolumeBitmap(drive);
                // ignore clusters still held by the temp file itself
                if (AnyUsed(bits, clusters, target + e.Vcn, len) && !extents.Any(x => x.Lcn < target + e.Vcn + len && x.Lcn + x.Length > target + e.Vcn))
                    throw new ClustersInUseException("Another file took the clusters in the meantime – that part is overwritten anyway.");
            }
            throw new IOException($"Windows refused to move data onto the clusters ({new Win32Exception(err).Message}, code {err}).");
        }
    }

    /// <summary>Temp file on the same drive (root, or temp folder as fallback)</summary>
    private static (FileStream Stream, string Path) CreateWipeFile(string drive, long bytes)
    {
        var candidates = new List<string> { drive + "\\" };
        foreach (var d in new[] { System.IO.Path.GetTempPath(), Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData) })
            if (d.StartsWith(drive, StringComparison.OrdinalIgnoreCase)) candidates.Add(d);
        Exception? last = null;
        foreach (var dir in candidates)
        {
            var path = System.IO.Path.Combine(dir, $"~purgia-wipe-{Guid.NewGuid():N}.tmp");
            try
            {
                var fs = new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 1 << 16, FileOptions.WriteThrough);
                try
                {
                    var zeros = new byte[1 << 20];
                    // >= 1 cluster, so it is never MFT-resident
                    for (long done = 0; done < bytes; done += zeros.Length)
                        fs.Write(zeros, 0, (int)Math.Min(zeros.Length, bytes - done));
                    fs.Flush(true);
                    return (fs, path);
                }
                catch
                {
                    fs.Dispose();
                    try { File.Delete(path); } catch { }
                    throw;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { last = ex; }
        }
        throw new IOException($"A temporary file could not be created on {drive}: {last?.Message}", last);
    }

    /// <summary>First free run of at least <paramref name="needed"/> clusters</summary>
    public static long FindFreeRun(byte[] bits, long clusters, long needed) => FindFreeRun(bits, clusters, needed, 0);

    public static long FindFreeRun(byte[] bits, long clusters, long needed, long from)
    {
        long run = 0, start = 0;
        for (long l = Math.Max(0, from); l < clusters; l++)
        {
            // fast skip of fully allocated bytes
            if ((l & 7) == 0 && l + 8 <= clusters && bits[l >> 3] == 0xFF) { run = 0; l += 7; continue; }
            bool used = (bits[l >> 3] & (1 << (int)(l & 7))) != 0;
            if (used) { run = 0; continue; }
            if (run == 0) start = l;
            if (++run >= needed) return start;
        }
        return -1;
    }

    // ------------------------------------------------------------------ P/Invoke

    private static class Native
    {
        public const uint GENERIC_READ = 0x80000000;
        public const uint FILE_READ_ATTRIBUTES = 0x0080;
        public const uint SYNCHRONIZE = 0x00100000;
        public const uint FSCTL_GET_VOLUME_BITMAP = 0x0009006F;
        public const uint FSCTL_GET_RETRIEVAL_POINTERS = 0x00090073;
        public const uint FSCTL_MOVE_FILE = 0x00090074;
        public const uint FSCTL_GET_NTFS_VOLUME_DATA = 0x00090064;
        public const uint IOCTL_STORAGE_QUERY_PROPERTY = 0x002D1400;
        public const int ERROR_MORE_DATA = 234;
        public const int ERROR_HANDLE_EOF = 38;

        [StructLayout(LayoutKind.Sequential)]
        public struct MOVE_FILE_DATA
        {
            public IntPtr FileHandle;
            public long StartingVcn;
            public long StartingLcn;
            public uint ClusterCount;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct STORAGE_PROPERTY_QUERY
        {
            public uint PropertyId;
            public uint QueryType;
            public byte AdditionalParameters;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct DEVICE_SEEK_PENALTY_DESCRIPTOR
        {
            public uint Version;
            public uint Size;
            [MarshalAs(UnmanagedType.U1)] public bool IncursSeekPenalty;
        }

        [StructLayout(LayoutKind.Sequential, Pack = 4)]
        public struct TOKEN_PRIVILEGES
        {
            public uint PrivilegeCount;
            public long Luid;
            public uint Attributes;
        }

        [DllImport("advapi32.dll", SetLastError = true)]
        public static extern bool OpenProcessToken(IntPtr process, uint access, out IntPtr token);

        [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode, EntryPoint = "LookupPrivilegeValueW")]
        public static extern bool LookupPrivilegeValue(string? system, string name, out long luid);

        [DllImport("advapi32.dll", SetLastError = true)]
        public static extern bool AdjustTokenPrivileges(IntPtr token, bool disableAll, ref TOKEN_PRIVILEGES newState, int len, IntPtr prev, IntPtr retLen);

        [DllImport("kernel32.dll")]
        public static extern IntPtr GetCurrentProcess();

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool CloseHandle(IntPtr h);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool DeviceIoControl(SafeFileHandle h, uint code, IntPtr inBuf, int inSize, IntPtr outBuf, int outSize, out int returned, IntPtr overlapped);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode, EntryPoint = "CreateFileW")]
        public static extern SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr sec, uint disposition, uint flags, IntPtr template);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool DeviceIoControl(SafeFileHandle h, uint code, ref long inBuf, int inSize, IntPtr outBuf, int outSize, out int returned, IntPtr overlapped);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool DeviceIoControl(SafeFileHandle h, uint code, ref MOVE_FILE_DATA inBuf, int inSize, IntPtr outBuf, int outSize, out int returned, IntPtr overlapped);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool DeviceIoControl(SafeFileHandle h, uint code, ref STORAGE_PROPERTY_QUERY inBuf, int inSize, IntPtr outBuf, int outSize, out int returned, IntPtr overlapped);
    }
}
