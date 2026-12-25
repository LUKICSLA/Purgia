using Purgia.Core.Util;

namespace Purgia.Core.IO;

public static partial class Wiper
{
    private const string WipeFolderPrefix = "PurgiaWipe_", WipeLockName = "wipe.lock";
    /// <summary>What a full drive may still report as free (reserved by the file system, freed by other programs meanwhile)</summary>
    private const long FullEnough = 64L << 20;

    /// <summary>The drive is full, not broken, unplugged or limited by a quota</summary>
    private static bool IsDiskFull(IOException ex) => OperatingSystem.IsWindows() ? (ex.HResult & 0xFFFF) is 112 or 39 : ex.HResult == 28 /* ENOSPC */;

    /// <summary>Removes what an erase of the free space left behind when Purgia was ended or the power went out; the files keep the drive full</summary>
    /// <returns>Freed bytes</returns>
    public static long RemoveUnfinished(string driveRoot)
    {
        long freed = 0;
        try
        {
            foreach (var dir in Directory.GetDirectories(driveRoot, WipeFolderPrefix + "*"))
            {
                if (!System.Text.RegularExpressions.Regex.IsMatch(Path.GetFileName(dir), $"^{WipeFolderPrefix}[a-z0-9]{{8}}$") || SafeWalker.IsReparseDirectory(dir)) continue;
                if (DateTime.UtcNow - Directory.GetCreationTimeUtc(dir) < TimeSpan.FromMinutes(1)) continue; // just being started by another Purgia
                try
                {
                    var lockFile = Path.Combine(dir, WipeLockName);
                    if (File.Exists(lockFile)) using (new FileStream(lockFile, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) { } // fails while an erase is running
                    var files = Directory.GetFiles(dir);
                    // only what Purgia itself creates
                    if (Directory.GetDirectories(dir).Length > 0
                        || files.Any(f => Path.GetFileName(f) != WipeLockName && !System.Text.RegularExpressions.Regex.IsMatch(Path.GetFileName(f), @"^\d{5}\.tmp$"))) continue;
                    foreach (var f in files)
                    {
                        long length = new FileInfo(f).Length;
                        File.Delete(f);
                        freed += length;
                    }
                    Directory.Delete(dir);
                    Log.Write($"WIPE removed the rest of an unfinished erase: {dir}");
                }
                catch (Exception ex) when (SafeWalker.IsIoNoise(ex)) { Log.Write($"WIPE {dir} stays: {ex.Message}"); }
            }
        }
        catch (Exception ex) when (SafeWalker.IsIoNoise(ex)) { }
        return freed;
    }

    /// <summary>Fills the free space of a drive with the passes (files of up to 1 GB), then deletes them; deleted files cannot be recovered afterwards.
    /// When it cannot fill the whole drive, <see cref="WipeResult.Errors"/> says why and <see cref="WipeResult.NotReached"/> how much is left</summary>
    public static WipeResult WipeFreeSpace(string driveRoot, WipeMethod m, WipeProgress? p, CancellationToken ct)
    {
        var r = new WipeResult();
        var folder = Path.Combine(driveRoot, WipeFolderPrefix + RandomName(8));
        Directory.CreateDirectory(folder);
        var files = new List<(string Path, long Length)>();
        FileStream? running = null;
        try
        {
            running = new FileStream(Path.Combine(folder, WipeLockName), FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose);
            if (OperatingSystem.IsWindows() && (File.GetAttributes(folder) & FileAttributes.Compressed) != 0)
            {
                // new files take over the compression of the folder; compressed zeros take no space, so nothing would be overwritten
                Native.Decompress(folder);
                if ((File.GetAttributes(folder) & FileAttributes.Compressed) != 0)
                    throw new IOException("The drive is compressed and Windows did not allow uncompressed files on it, so its free space cannot be overwritten.");
            }
            if (p is not null)
            {
                long free = new DriveInfo(driveRoot).AvailableFreeSpace;
                p.Total = Planned(free, m) + (m.Passes.Count == 1 && m.Verify ? free : 0); // a single verified pass is written twice, see below
                p.Current = driveRoot;
            }
            // first pass creates the files until the disk is full
            var first = m.Passes[0];
            var rnd = first.Kind == PassKind.Random ? new RandomStream() : null;
            var buffer = new byte[Buf];
            bool full = false;
            if (p is not null) { p.Pass = 1; p.Passes = m.Passes.Count; }
            while (!full)
            {
                ct.ThrowIfCancellationRequested();
                var file = Path.Combine(folder, $"{files.Count:D5}.tmp");
                long written = 0;
                try
                {
                    using var fs = new FileStream(file, FileMode.CreateNew, FileAccess.Write, FileShare.None, 0 /* a buffer would hide that the last bits did not fit */, FileOptions.WriteThrough);
                    while (written < (1L << 30))
                    {
                        ct.ThrowIfCancellationRequested();
                        first.FillBuffer(buffer, Buf, written, rnd);
                        try { fs.Write(buffer, 0, Buf); }
                        catch (IOException ex)
                        {
                            if (!IsDiskFull(ex)) Stopped(ex);
                            // last bits: smaller writes
                            full = true;
                            for (int size = Buf / 2; size >= 512; size /= 2)
                                try { fs.Write(buffer, 0, size); written += size; p?.Add(size); } catch (IOException) { }
                            break;
                        }
                        written += Buf;
                        p?.Add(Buf);
                    }
                    fs.Flush(flushToDisk: true);
                }
                catch (IOException ex)
                {
                    full = true; // no more space we may use
                    if (!IsDiskFull(ex)) Stopped(ex);
                }
                if (File.Exists(file)) written = new FileInfo(file).Length; // the last write may have fitted only partly
                if (written > 0) files.Add((file, written));
                if (written == 0) full = true;
            }
            rnd?.Dispose();
            try
            {
                long left = new DriveInfo(driveRoot).AvailableFreeSpace;
                if (left > FullEnough || r.Errors.Count > 0) r.NotReached = left;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Stopped(ex); }

            // the other passes overwrite the same files in place
            if (m.Passes.Count > 1 || m.Verify)
            {
                var rest = new WipeMethod(m.Id, m.Name, m.Passes.Skip(1).ToList(), m.Verify, m.Note);
                foreach (var (path, length) in files)
                {
                    // a single verified pass: read back what the first pass wrote is not possible for random - rewrite and verify
                    var again = rest.Passes.Count == 0 ? new WipeMethod(m.Id, m.Name, new[] { first }, true, m.Note) : rest;
                    var fs = OpenForOverwrite(path);
                    try { if (!OverwriteFile(ref fs, new() { (0, length) }, again, p, ct)) r.VerifyFailed = true; }
                    finally { fs.Dispose(); }
                }
            }
            r.Bytes = files.Sum(f => f.Length);
            Log.Write($"WIPE free space {driveRoot}: {r.Bytes} B, {m.Display}");
            if (r.Bytes > 0) ActivityStore.Count(ActivityCounter.FreeSpaceErased);
            ActivityStore.Count(ActivityCounter.BytesErased, r.Bytes);
        }
        finally
        {
            running?.Dispose();
            foreach (var (path, _) in files) { try { File.Delete(path); } catch (Exception ex) when (SafeWalker.IsIoNoise(ex)) { } }
            try { Directory.Delete(folder, true); } catch (Exception ex) when (SafeWalker.IsIoNoise(ex)) { }
        }
        return r;

        void Stopped(Exception ex)
        {
            if (r.Errors.Contains(ex.Message)) return;
            r.Failed++;
            r.Errors.Add(ex.Message);
            Log.Write($"ERROR free space of {driveRoot}: {ex.Message}");
        }
    }
}
