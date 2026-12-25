using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using Purgia.Core.Util;

namespace Purgia.Core.Defrag;

/// <summary>Defragmentation via the Windows FSCTL API (safe on power loss); SSDs only get TRIM</summary>
public static partial class Defragmenter
{
    // ------------------------------------------------------------------ file defragmentation

    /// <summary>Moves the file into one free region; returns fragments after (admin)</summary>
    /// <param name="map">Keep one for all files of a run: reading the map of a big drive takes longer than moving a small file</param>
    public static int DefragmentFile(string path, CancellationToken ct, FreeSpaceMap? map = null)
    {
        string drive = System.IO.Path.GetPathRoot(System.IO.Path.GetFullPath(path))![..2];
        var attrs = File.GetAttributes(path);
        if ((attrs & (FileAttributes.Compressed | FileAttributes.SparseFile | FileAttributes.Encrypted)) != 0)
            throw new NotSupportedException("Compressed, sparse and encrypted files are skipped - NTFS can only move them in special blocks.");

        EnableManageVolumePrivilege();
        using var file = OpenFile(path);
        if (file.IsInvalid) throw new Win32Exception(Marshal.GetLastWin32Error());

        var extents = GetExtents(file).Where(e => e.Lcn >= 0).ToList();
        int before = CountFragments(extents);
        if (before < 2) return before;
        long needed = extents.Sum(e => e.Length);

        using var vol = OpenVolume(drive, Native.GENERIC_READ);
        map ??= new FreeSpaceMap();
        void Read()
        {
            var (bits, clusters) = ReadVolumeBitmap(drive);
            map.Set(drive, bits, clusters);
            if (GetMftZone(vol) is { } zone) map.Use(zone.Start, zone.End - zone.Start); // never target it - NTFS refuses data there
        }
        bool justRead = !map.IsCurrent(drive);
        if (justRead) Read();

        int lastError = 0;
        long searchFrom = 0;
        for (int attempt = 0; attempt < 8; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            long target = map.Find(needed, searchFrom);
            if (target < 0 && !justRead)
            {
                Read(); // places left by the files moved before are free now
                justRead = true;
                target = map.Find(needed, 0);
            }
            if (target < 0) throw new IOException($"There is no contiguous free space of {needed:N0} clusters on the drive for this file.");

            bool ok = MoveExtentsTo(vol, file, extents, target, out int err);
            if (!ok) lastError = err;
            extents = GetExtents(file).Where(e => e.Lcn >= 0).ToList();
            map.Use(target, needed); // taken now, or refused - then the next one is tried
            if (ok || CountFragments(extents) < 2) break;
            if (!justRead)
            {
                Read(); // another program may have written there since
                justRead = true;
                map.Use(target, needed);
            }
            searchFrom = target + needed;
        }

        int after = CountFragments(extents);
        Log.Write($"DEFRAG {path} -> {after} fragments" + (lastError != 0 ? $" (last error {lastError})" : ""));
        if (after > 1 && lastError != 0)
            throw new IOException($"Windows refused to move the file: {new Win32Exception(lastError).Message} (code {lastError}).");
        if (after < before)
        {
            ActivityStore.Count(ActivityCounter.FilesDefragmented);
            ActivityStore.Count(ActivityCounter.FragmentsRemoved, before - after);
        }
        return after;
    }

    /// <summary>Moves all extents contiguously to <paramref name="target"/></summary>
    private static bool MoveExtentsTo(SafeFileHandle vol, SafeFileHandle file, List<Extent> extents, long target, out int error)
    {
        error = 0;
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
                error = Marshal.GetLastWin32Error();
                return false;
            }
            offset += e.Length;
        }
        return true;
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
}
