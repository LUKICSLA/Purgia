using System.Buffers;
using System.Collections.Concurrent;
using System.Security.Cryptography;
using Purgia.Core.IO;
using Purgia.Core.Util;

namespace Purgia.Core.Analysis;

/// <summary>Shared live progress for the finders</summary>
public sealed class FinderProgress
{
    public long Scanned;
    public long Processed;
    public long Total;
    public volatile string Phase = "";
    public volatile string CurrentPath = "";
}

// ======================================================================== Large files

public static class LargeFileFinder
{
    public static List<FsEntry> Find(string root, long minBytes, int topN, IReadOnlyList<string> exclusions,
        FinderProgress progress, CancellationToken ct)
    {
        progress.Phase = "Searching for large files";
        LiveLog.Section($"Large files over {ByteSize.Format(minBytes)}: {root}");
        var excluded = new PathFilter(exclusions);
        var heap = new PriorityQueue<FsEntry, long>();
        foreach (var f in BigFiles.Find(root, minBytes, excluded, n => progress.Scanned = n, d => { progress.CurrentPath = d; LiveLog.Scan(d); }, ct))
        {
            if (excluded.Contains(f.Path)) continue;

            if (heap.Count < topN || (heap.TryPeek(out _, out var min) && f.Length > min))
                LiveLog.Info($"Found  {ByteSize.Format(f.Length)}  {f.Path}");
            if (heap.Count < topN) heap.Enqueue(f, f.Length);
            else if (heap.TryPeek(out _, out var smallest) && f.Length > smallest)
            {
                heap.Dequeue();
                heap.Enqueue(f, f.Length);
            }
        }

        var list = new List<FsEntry>(heap.Count);
        while (heap.Count > 0) list.Add(heap.Dequeue());
        list.Reverse();
        LiveLog.Done($"Done: {list.Count:N0} large files, {ByteSize.Format(list.Sum(x => x.Length))} in total");
        return list;
    }
}

// ======================================================================== Duplicates

public sealed class DuplicateGroup
{
    public required long Size { get; init; }
    public required string Hash { get; init; }
    public required List<FsEntry> Files { get; init; }
    public long WastedBytes => Size * (Files.Count - 1);
}

/// <summary>Duplicates: same size -> same start/end fingerprint -> same SHA-256</summary>
public static class DuplicateFinder
{
    private const int PartialBlock = 64 * 1024;

    public static List<DuplicateGroup> Find(string root, long minBytes, IReadOnlyList<string> exclusions,
        FinderProgress progress, CancellationToken ct)
    {
        // 1) group by size
        progress.Phase = "Scanning files";
        LiveLog.Section($"Duplicates: {root}");
        var excluded = new PathFilter(exclusions);
        var bySize = new Dictionary<long, List<FsEntry>>();
        foreach (var f in BigFiles.Find(root, minBytes, excluded, n => progress.Scanned = n, d => { progress.CurrentPath = d; LiveLog.Scan(d); }, ct))
        {
            if (excluded.Contains(f.Path)) continue;
            if (!bySize.TryGetValue(f.Length, out var l)) bySize[f.Length] = l = new List<FsEntry>();
            l.Add(f);
        }

        var candidates = bySize.Values.Where(l => l.Count > 1).ToList();
        var parallel = ScanTuning.Parallel(ct);

        // 2) partial fingerprint
        LiveLog.Info($"Candidates with the same size: {candidates.Sum(l => l.Count):N0} files in {candidates.Count:N0} groups");
        progress.Phase = "Comparing file starts and ends";
        progress.Processed = 0;
        progress.Total = candidates.Sum(l => (long)l.Count);
        var partialGroups = new ConcurrentBag<List<FsEntry>>();
        Parallel.ForEach(candidates, parallel, group =>
        {
            var byPartial = new Dictionary<string, List<FsEntry>>();
            foreach (var f in group)
            {
                ct.ThrowIfCancellationRequested(); // thousands of files can share one size
                progress.CurrentPath = f.Path;
                LiveLog.Scan("Fingerprint  " + f.Path);
                var h = PartialHash(f.Path, f.Length);
                Interlocked.Increment(ref progress.Processed);
                if (h is null) continue;
                if (!byPartial.TryGetValue(h, out var l)) byPartial[h] = l = new List<FsEntry>();
                l.Add(f);
            }
            foreach (var l in byPartial.Values.Where(l => l.Count > 1))
            {
                // hard links to the same data are one file, not duplicates
                var real = OperatingSystem.IsWindows() ? CollapseHardLinks(l, ct) : l;
                if (real.Count > 1) partialGroups.Add(real);
            }
        });

        // 3) full hash (small files are already covered by the fingerprint)
        progress.Phase = "Verifying full content (SHA-256)";
        progress.Processed = 0;
        progress.Total = partialGroups.Sum(l => l.Sum(f => f.Length)); // bytes: one video takes as long as thousands of photos
        var result = new ConcurrentBag<DuplicateGroup>();
        Parallel.ForEach(partialGroups, parallel, group =>
        {
            long size = group[0].Length;
            if (size <= PartialBlock * 2)
            {
                Interlocked.Add(ref progress.Processed, size * group.Count);
                result.Add(new DuplicateGroup { Size = size, Hash = "≤128 KB", Files = group });
                return;
            }
            var byFull = new Dictionary<string, List<FsEntry>>();
            foreach (var f in group)
            {
                progress.CurrentPath = f.Path;
                LiveLog.Scan("SHA-256  " + f.Path);
                var h = FullHash(f.Path, ct);
                Interlocked.Add(ref progress.Processed, size);
                if (h is null) continue;
                if (!byFull.TryGetValue(h, out var l)) byFull[h] = l = new List<FsEntry>();
                l.Add(f);
            }
            foreach (var (hash, l) in byFull)
                if (l.Count > 1) result.Add(new DuplicateGroup { Size = size, Hash = hash, Files = l });
        });

        var ordered = result.OrderByDescending(g => g.WastedBytes).ToList();
        LiveLog.Done($"Done: {ordered.Count:N0} duplicate groups, {ByteSize.Format(ordered.Sum(g => g.WastedBytes))} wasted");
        return ordered;
    }

    private static List<FsEntry> CollapseHardLinks(List<FsEntry> files, CancellationToken ct)
    {
        var seen = new HashSet<(uint, ulong)>();
        var list = new List<FsEntry>();
        foreach (var f in files)
        {
            ct.ThrowIfCancellationRequested();
            if (HardLinks.FileId(f.Path) is not { } id || seen.Add((id.Volume, id.Index))) list.Add(f);
        }
        return list;
    }

    // read straight into our own buffer (bufferSize 0), a second one inside the stream would only copy the data
    private static FileStream Open(string path, FileOptions options) =>
        new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 0, options);

    private static string? PartialHash(string path, long length)
    {
        var buf = ArrayPool<byte>.Shared.Rent(PartialBlock);
        try
        {
            using var fs = Open(path, FileOptions.None);
            using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            int n = ReadFull(fs, buf, PartialBlock);
            sha.AppendData(buf, 0, n);
            if (length > PartialBlock * 2)
            {
                fs.Seek(-PartialBlock, SeekOrigin.End);
                n = ReadFull(fs, buf, PartialBlock);
                sha.AppendData(buf, 0, n);
            }
            else if (length > PartialBlock)
            {
                n = ReadFull(fs, buf, PartialBlock);
                sha.AppendData(buf, 0, n);
            }
            return Convert.ToHexString(sha.GetHashAndReset());
        }
        catch (Exception ex) when (SafeWalker.IsIoNoise(ex)) { return null; }
        finally { ArrayPool<byte>.Shared.Return(buf); }
    }

    private static string? FullHash(string path, CancellationToken ct)
    {
        var buf = ArrayPool<byte>.Shared.Rent(1 << 20);
        try
        {
            using var fs = Open(path, FileOptions.SequentialScan);
            using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            int n;
            while ((n = fs.Read(buf, 0, buf.Length)) > 0)
            {
                ct.ThrowIfCancellationRequested();
                sha.AppendData(buf, 0, n);
            }
            return Convert.ToHexString(sha.GetHashAndReset());
        }
        catch (Exception ex) when (SafeWalker.IsIoNoise(ex)) { return null; }
        finally { ArrayPool<byte>.Shared.Return(buf); }
    }

    private static int ReadFull(Stream s, byte[] buf, int count)
    {
        int total = 0, n;
        while (total < count && (n = s.Read(buf, total, count - total)) > 0) total += n;
        return total;
    }
}

// ======================================================================== Empty folders

public static class EmptyFolderFinder
{
    public static readonly string[] JunkFiles = { "desktop.ini", "Thumbs.db", ".DS_Store", "ehthumbs.db" };

    /// <summary>Top-most empty folders (their empty subtrees go with them)</summary>
    public static List<string> Find(string root, bool ignoreJunk, IReadOnlyList<string> exclusions,
        FinderProgress progress, CancellationToken ct)
    {
        progress.Phase = "Searching for empty folders";
        LiveLog.Section($"Empty folders: {root}");
        var result = new List<string>();
        var excluded = new PathFilter(exclusions);
        var reader = FolderReader.Open(root, s => progress.CurrentPath = s, ct);
        foreach (var child in reader.Read(root, (_, isDirectory, isLink) => isDirectory && !isLink))
        {
            if (ScanTuning.IsSkipped(child.Path)) continue;
            Visit(child.Path, ignoreJunk, excluded, reader, progress, result, ct);
        }
        // the table is a moment old and does not know what the user may open
        if (reader.FromTable) result.RemoveAll(d => !IsStillEmpty(d, ignoreJunk));
        result.Sort(StringComparer.OrdinalIgnoreCase);
        LiveLog.Done($"Done: {result.Count:N0} empty folders");
        return result;
    }

    /// <summary>Returns true if the folder is (recursively) empty</summary>
    private static bool Visit(string dir, bool ignoreJunk, PathFilter excluded, FolderReader reader, FinderProgress progress,
        List<string> result, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        progress.CurrentPath = dir;
        Interlocked.Increment(ref progress.Scanned);
        LiveLog.Scan(dir);

        bool empty = true;
        var folders = reader.Read(dir, (name, isDirectory, isLink) =>
        {
            if (isDirectory && !isLink) return true;
            if (isDirectory || isLink || !(ignoreJunk && IsJunk(name))) empty = false;
            return false;
        });
        int before = result.Count; // everything added from here on lies below this folder

        foreach (var e in folders)
        {
            if (ScanTuning.IsSkipped(e.Path) || !Visit(e.Path, ignoreJunk, excluded, reader, progress, result, ct)) empty = false;
        }

        if (empty && !excluded.Contains(dir) && PathSafety.CanUserDelete(dir, true, out _) && IsAccessible(dir))
        {
            // whole subtree empty - the parent is enough
            result.RemoveRange(before, result.Count - before);
            result.Add(dir);
            LiveLog.Info("Empty  " + dir);
            return true;
        }

        // not empty (or protected) - keep its empty children
        return false;
    }

    private static bool IsJunk(ReadOnlySpan<char> name)
    {
        foreach (var j in JunkFiles)
            if (name.Equals(j, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    private static bool IsAccessible(string dir)
    {
        try { using var e = Directory.EnumerateFileSystemEntries(dir).GetEnumerator(); e.MoveNext(); return true; }
        catch { return false; }
    }

    /// <summary>Re-checks emptiness right before deletion</summary>
    public static bool IsStillEmpty(string dir, bool ignoreJunk)
    {
        if (!Directory.Exists(dir) || SafeWalker.IsReparseDirectory(dir)) return false;
        var stack = new Stack<string>();
        stack.Push(dir);
        while (stack.Count > 0)
        {
            var d = stack.Pop();
            List<string> entries;
            try { entries = Directory.EnumerateFileSystemEntries(d).ToList(); }
            catch { return false; }
            foreach (var e in entries)
            {
                FileAttributes a;
                try { a = File.GetAttributes(e); } catch { return false; }
                if ((a & FileAttributes.ReparsePoint) != 0) return false;
                if ((a & FileAttributes.Directory) != 0) stack.Push(e);
                else if (!(ignoreJunk && IsJunk(Path.GetFileName(e)))) return false;
            }
        }
        return true;
    }
}
