using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Microsoft.Win32.SafeHandles;
using Purgia.Core.Util;

namespace Purgia.Core.IO;

/// <summary>Irreversible overwrite of files, folders, free space, partitions and whole disks</summary>
public static partial class Wiper
{
    private const int Buf = 1 << 20;
    private const int HeadTail = 16 * 1024;

    /// <summary>Bytes written (and read back) when erasing this much data</summary>
    public static long Planned(long length, WipeMethod m)
    {
        long per = m.HeadAndTailOnly ? Math.Min(length, 2L * HeadTail) : length;
        return per * m.Passes.Count + (m.Verify ? per : 0);
    }

    // ------------------------------------------------------------------ overwrite core

    /// <summary>Regions of a file of this length that the method overwrites</summary>
    public static List<(long Start, long Length)> Regions(long length, WipeMethod m)
    {
        if (length <= 0) return new();
        if (!m.HeadAndTailOnly || length <= 2 * HeadTail) return new() { (0, length) };
        return new() { (0, HeadTail), (length - HeadTail, HeadTail) };
    }

    /// <summary>Runs every pass over the regions through the writer; reads back the last pass when the method verifies. False = verification failed</summary>
    public static bool Overwrite(Action<long, byte[], int> write, Func<long, byte[], int, int>? read, Action flush, List<(long Start, long Length)> regions,
        WipeMethod m, WipeProgress? p, CancellationToken ct, int chunk = Buf)
    {
        var buffer = new byte[chunk];
        var check = m.Verify && read is not null ? new byte[chunk] : null;
        RandomStream? last = null;
        try
        {
            for (int i = 0; i < m.Passes.Count; i++)
            {
                var pass = m.Passes[i];
                if (p is not null) { p.Pass = i + 1; p.Passes = m.Passes.Count; p.Verifying = false; }
                last?.Dispose();
                last = pass.Kind == PassKind.Random ? new RandomStream() : null;
                foreach (var (start, length) in regions)
                    for (long done = 0; done < length;)
                    {
                        ct.ThrowIfCancellationRequested();
                        int n = (int)Math.Min(chunk, length - done);
                        pass.FillBuffer(buffer, n, start + done, last);
                        write(start + done, buffer, n);
                        done += n;
                        p?.Add(n);
                    }
                flush();
            }
            if (check is null || read is null) return true;

            // read back the last pass
            var final = m.Passes[^1];
            if (p is not null) p.Verifying = true;
            foreach (var (start, length) in regions)
                for (long done = 0; done < length;)
                {
                    ct.ThrowIfCancellationRequested();
                    int n = (int)Math.Min(chunk, length - done);
                    final.FillBuffer(buffer, n, start + done, last);
                    int got = read(start + done, check, n);
                    if (got != n || !buffer.AsSpan(0, n).SequenceEqual(check.AsSpan(0, n))) return false;
                    done += n;
                    p?.Add(n);
                }
            return true;
        }
        finally { last?.Dispose(); }
    }

    private static FileStream OpenForOverwrite(string path) => new(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None, 4096, FileOptions.WriteThrough);

    /// <summary>Overwrites parts of a file; the read-back comes from the drive, not from the Windows file cache</summary>
    /// <param name="fs">Closed while reading back</param>
    private static bool OverwriteFile(ref FileStream fs, List<(long, long)> regions, WipeMethod m, WipeProgress? p, CancellationToken ct)
    {
        var file = fs;
        var path = fs.Name;
        UncachedReader? raw = null;
        bool ok;
        try
        {
            ok = Overwrite(
                (pos, b, n) => { file.Position = pos; file.Write(b, 0, n); },
                (pos, b, n) =>
                {
                    if (raw is null) { file.Dispose(); raw = new UncachedReader(path); }
                    return raw.Read(pos, b, n);
                },
                () => file.Flush(flushToDisk: true), regions, m, p, ct);
        }
        finally { raw?.Dispose(); }
        if (raw is not null) fs = OpenForOverwrite(path);
        return ok;
    }

    /// <summary>Reads around the file cache; that needs whole sectors and an aligned buffer</summary>
    private sealed unsafe class UncachedReader : IDisposable
    {
        private const int Align = 4096, Size = Buf + 2 * Align;
        private const FileOptions NoBuffering = (FileOptions)0x20000000;
        private readonly SafeFileHandle _handle;
        private readonly void* _buffer = NativeMemory.AlignedAlloc(Size, Align);

        public UncachedReader(string path)
        {
            try { _handle = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.None, OperatingSystem.IsWindows() ? NoBuffering : FileOptions.None); }
            catch { NativeMemory.AlignedFree(_buffer); throw; }
        }

        public int Read(long pos, byte[] target, int count)
        {
            long start = pos / Align * Align;
            int skip = (int)(pos - start), want = (skip + count + Align - 1) / Align * Align, got = 0;
            while (got < want)
            {
                int n = RandomAccess.Read(_handle, new Span<byte>((byte*)_buffer + got, want - got), start + got);
                got += n;
                if (n == 0 || n % Align != 0) break; // end of the file
            }
            int usable = Math.Clamp(got - skip, 0, count);
            new ReadOnlySpan<byte>((byte*)_buffer + skip, usable).CopyTo(target);
            return usable;
        }

        public void Dispose()
        {
            _handle.Dispose();
            NativeMemory.AlignedFree(_buffer);
        }
    }

    // ------------------------------------------------------------------ files and folders

    /// <summary>Overwrites a file (also its alternate streams and the slack of its last cluster), renames it several times, then deletes it.
    /// Of a file with more names (hard links) only this name is removed; the data is overwritten with the last one.</summary>
    public static bool WipeFile(string path, WipeMethod m, WipeProgress? p, CancellationToken ct, out string? error, bool checkSafety = true, int renames = 3)
    {
        var r = WipeFileCore(path, m, p, ct, checkSafety, renames, null);
        error = r.Error;
        return r.Gone;
    }

    /// <summary>How the erase of one file ended; a file can be gone although its data could not be verified</summary>
    private readonly record struct FileWipe(bool Gone, bool Verified, string? Error, bool Overwritten = true)
    {
        public static readonly FileWipe Done = new(true, true, null);
        public static readonly FileWipe OnlyDeleted = new(true, true, null, false);
        public static FileWipe Failed(string error) => new(false, true, error);
    }

    /// <summary>Erases one file and adds how it ended to <paramref name="r"/></summary>
    private static void WipeInto(WipeResult r, string path, long length, WipeMethod m, WipeProgress? p, CancellationToken ct, bool checkSafety)
    {
        bool compressed = IsCompressed(path);
        int kept = r.Shared.Count;
        FileWipe one;
        try { one = WipeFileCore(path, m, p, ct, checkSafety, 3, r.Shared); }
        catch (OperationCanceledException) { r.Interrupted = path; throw; }
        if (one.Gone)
        {
            r.Files++;
            if (r.Shared.Count <= kept) r.Bytes += length; // with another name left the space is not free
            if (compressed) r.WereCompressed++;
            if (!one.Overwritten) r.NotOverwritten++;
        }
        else r.Failed++;
        if (!one.Verified) r.VerifyFailed = true;
        if (one.Error is not null) r.Errors.Add(one.Error);
    }

    private static FileWipe WipeFileCore(string path, WipeMethod m, WipeProgress? p, CancellationToken ct, bool checkSafety, int renames, HashSet<(uint, ulong)>? shared)
    {
        try
        {
            if (checkSafety && !PathSafety.CanUserDelete(path, false, out var reason)) return FileWipe.Failed($"{path}: {reason}");
            var attr = File.GetAttributes(path);
            var kind = Reparse.KindOf(path, attr);
            var id = HardLinks.FileId(path);
            if (kind is ReparseKind.None or ReparseKind.Cloud && id is { Links: > 1 } other)
            {
                if ((attr & FileAttributes.ReadOnly) != 0) File.SetAttributes(path, attr & ~FileAttributes.ReadOnly);
                File.Delete(path);
                shared?.Add((other.Volume, other.Index));
                Log.Write($"DEL  {path} (hard link, the other name keeps the data)");
                return FileWipe.Done;
            }
            if ((attr & (FileAttributes.ReadOnly | FileAttributes.Hidden | FileAttributes.System)) != 0)
                File.SetAttributes(path, attr & ~(FileAttributes.ReadOnly | FileAttributes.Hidden | FileAttributes.System));
            if (kind == ReparseKind.Link) { File.Delete(path); return FileWipe.Done; } // its target is not ours
            if (kind == ReparseKind.Other || kind == ReparseKind.Cloud && !Reparse.IsDownloaded(attr))
            {
                // overwriting would first download the file, or write somewhere else than the old data is
                File.Delete(path);
                Log.Write($"DEL  {path} (not overwritten, its content is not in the file)");
                return FileWipe.OnlyDeleted;
            }
            if (p is not null) p.Current = path;
            long size = new FileInfo(path).Length;

            bool ok = true;
            if (OperatingSystem.IsWindows())
            {
                // compressed data would be written to new clusters - decompress in place first
                if ((attr & FileAttributes.Compressed) != 0) Native.Decompress(path);
                foreach (var stream in Native.AlternateStreams(path)) ok &= WipeStream(path + stream, m, p, ct, slack: false);
            }
            ok &= WipeStream(path, m, p, ct, slack: true);
            if (id is { } last) shared?.Remove((last.Volume, last.Index));

            // hide the name: rename to random names of the same length, old timestamps
            var dir = Path.GetDirectoryName(path)!;
            var current = path;
            int nameLength = Math.Max(8, Path.GetFileName(path).Length);
            for (int i = 0; i < renames; i++)
            {
                var next = Path.Combine(dir, RandomName(nameLength));
                if (File.Exists(next)) continue;
                File.Move(current, next);
                current = next;
            }
            var old = new DateTime(2000, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            try { File.SetCreationTimeUtc(current, old); File.SetLastWriteTimeUtc(current, old); File.SetLastAccessTimeUtc(current, old); } catch (IOException) { }
            File.Delete(current);
            Log.Write($"SHRED {path}");
            ActivityStore.Count(ActivityCounter.FilesErased);
            ActivityStore.Count(ActivityCounter.BytesErased, m.HeadAndTailOnly ? Math.Min(size, 2L * HeadTail) : size);
            return ok ? FileWipe.Done : new FileWipe(true, false, $"{path}: the read-back did not match - the drive may remap writes (SSD or a failing disk)");
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) when (SafeWalker.IsIoNoise(ex))
        {
            return FileWipe.Failed($"{path}: {ex.Message}");
        }
    }

    /// <summary>Compressed by NTFS or with "compact /exe" (the Compression page)</summary>
    private static bool IsCompressed(string path)
    {
        if (!OperatingSystem.IsWindows()) return false;
        try { return (File.GetAttributes(path) & FileAttributes.Compressed) != 0 || Native.IsPacked(path); }
        catch (Exception ex) when (SafeWalker.IsIoNoise(ex)) { return false; }
    }

    private static bool WipeStream(string path, WipeMethod m, WipeProgress? p, CancellationToken ct, bool slack)
    {
        var fs = OpenForOverwrite(path);
        try
        {
            long length = fs.Length;
            var regions = Regions(length, m);
            // slack of the last cluster (only for files that are surely outside the MFT record)
            long cluster = OperatingSystem.IsWindows() ? Native.ClusterSize(path) : 4096;
            if (slack && !m.HeadAndTailOnly && length > cluster && length % cluster != 0)
            {
                long rounded = (length + cluster - 1) / cluster * cluster;
                fs.SetLength(rounded);
                regions = new() { (0, rounded) };
            }
            bool ok = OverwriteFile(ref fs, regions, m, p, ct);
            fs.SetLength(0);
            fs.Flush(flushToDisk: true);
            return ok;
        }
        finally { fs.Dispose(); }
    }

    private static string RandomName(int length)
    {
        const string chars = "abcdefghijklmnopqrstuvwxyz0123456789";
        var b = RandomNumberGenerator.GetBytes(length);
        return new string(b.Select(x => chars[x % chars.Length]).ToArray());
    }

    /// <summary>Erases every file of a folder tree, then removes the folders under random names; links are unlinked, never followed</summary>
    public static WipeResult WipeFolder(string dir, WipeMethod m, WipeProgress? p, CancellationToken ct, bool checkSafety = true)
    {
        var r = new WipeResult();
        WipeFolderInto(r, dir, m, p, ct, checkSafety);
        return r;
    }

    private static void WipeFolderInto(WipeResult r, string dir, WipeMethod m, WipeProgress? p, CancellationToken ct, bool checkSafety)
    {
        if (checkSafety && !PathSafety.CanUserDelete(dir, true, out var reason)) { r.Failed++; r.Errors.Add($"{dir}: {reason}"); return; }
        if (!Directory.Exists(dir)) return;
        if (Reparse.IsLinkedDirectory(dir)) { try { Directory.Delete(dir, false); } catch (Exception ex) when (SafeWalker.IsIoNoise(ex)) { r.Errors.Add(ex.Message); } return; }

        int before = r.Files;
        var dirs = new List<string>();
        foreach (var (f, kind) in SafeWalker.EnumerateForDeletion(dir, dirs, ct))
        {
            if (!f.IsDirectory && kind != ReparseKind.Link) WipeInto(r, f.Path, SizeHere(f), m, p, ct, checkSafety: false);
            else // remove the link only
                try { if (f.IsDirectory) Directory.Delete(f.Path, false); else File.Delete(f.Path); } catch (Exception ex) when (SafeWalker.IsIoNoise(ex)) { }
        }
        foreach (var d in dirs.OrderByDescending(x => x.Length))
        {
            try
            {
                if (Directory.EnumerateFileSystemEntries(d).Any()) continue;
                var parent = Path.GetDirectoryName(d)!;
                var renamed = Path.Combine(parent, RandomName(Math.Max(8, Path.GetFileName(d).Length)));
                Directory.Move(d, renamed);
                Directory.Delete(renamed);
            }
            catch (Exception ex) when (SafeWalker.IsIoNoise(ex)) { r.Errors.Add($"{d}: {ex.Message}"); }
        }
        Log.Write($"SHRED folder {dir}: {r.Files - before} files");
    }

    /// <summary>An online-only file takes up no space on this PC</summary>
    private static long SizeHere(FsEntry f) => Reparse.IsDownloaded(f.Attributes) ? f.Length : 0;

    /// <summary>Files and folders in one go</summary>
    /// <param name="excluded">Folders that are never deleted; an item inside one, or with one inside, stays whole</param>
    /// <param name="into">Filled as it goes, so the caller knows what was erased before a cancel</param>
    public static WipeResult WipePaths(IEnumerable<string> paths, WipeMethod m, WipeProgress? p, CancellationToken ct, PathFilter? excluded = null, WipeResult? into = null)
    {
        var r = into ?? new WipeResult();
        foreach (var path in paths)
        {
            ct.ThrowIfCancellationRequested();
            bool folder = Directory.Exists(path);
            if (excluded?.WhyKept(path, folder) is { } kept)
            {
                r.Failed++;
                r.Errors.Add($"{path}: {kept}");
            }
            else if (folder) WipeFolderInto(r, path, m, p, ct, checkSafety: true);
            else if (File.Exists(path))
                WipeInto(r, path, SizeHere(path), m, p, ct, checkSafety: true);
        }
        return r;
    }

    private static long SizeHere(string path)
    {
        var f = new FileInfo(path);
        return Reparse.IsDownloaded(f.Attributes) ? f.Length : 0;
    }

    /// <summary>Total bytes of files under the paths (for progress)</summary>
    public static long SizeOf(IEnumerable<string> paths, CancellationToken ct = default)
    {
        long total = 0;
        foreach (var path in paths)
        {
            if (Directory.Exists(path)) total += SafeWalker.EnumerateForDeletion(path, [], ct).Where(f => !f.Entry.IsDirectory && f.Kind != ReparseKind.Link).Sum(f => SizeHere(f.Entry));
            else if (File.Exists(path)) total += SizeHere(path);
        }
        return total;
    }
}
