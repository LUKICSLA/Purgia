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
        var heap = new PriorityQueue<FsEntry, long>();
        foreach (var f in SafeWalker.EnumerateFiles(root, "*", true, ct, d => { progress.CurrentPath = d; LiveLog.Scan(d); }))
        {
            Interlocked.Increment(ref progress.Scanned);
            if (f.Length < minBytes) continue;
            if (IsExcluded(f.Path, exclusions)) continue;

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

    internal static bool IsExcluded(string path, IReadOnlyList<string> exclusions)
    {
        foreach (var e in exclusions)
        {
            if (string.IsNullOrWhiteSpace(e)) continue;
            try { if (PathSafety.IsSameOrUnder(path, e)) return true; } catch { }
        }
        return false;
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
        var bySize = new Dictionary<long, List<FsEntry>>();
        foreach (var f in SafeWalker.EnumerateFiles(root, "*", true, ct, d => { progress.CurrentPath = d; LiveLog.Scan(d); }))
        {
            Interlocked.Increment(ref progress.Scanned);
            if (f.Length < Math.Max(1, minBytes)) continue;
            if (LargeFileFinder.IsExcluded(f.Path, exclusions)) continue;
            if (!bySize.TryGetValue(f.Length, out var l)) bySize[f.Length] = l = new List<FsEntry>();
            l.Add(f);
        }

        var candidates = bySize.Values.Where(l => l.Count > 1).ToList();
        // hard links to the same data are one file, not duplicates
        if (OperatingSystem.IsWindows())
            candidates = candidates.Select(CollapseHardLinks).Where(l => l.Count > 1).ToList();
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
                progress.CurrentPath = f.Path;
                LiveLog.Scan("Fingerprint  " + f.Path);
                var h = PartialHash(f.Path, f.Length);
                Interlocked.Increment(ref progress.Processed);
                if (h is null) continue;
                if (!byPartial.TryGetValue(h, out var l)) byPartial[h] = l = new List<FsEntry>();
                l.Add(f);
            }
            foreach (var l in byPartial.Values.Where(l => l.Count > 1)) partialGroups.Add(l);
        });

        // 3) full hash (small files are already covered by the fingerprint)
        progress.Phase = "Verifying full content (SHA-256)";
        progress.Processed = 0;
        progress.Total = partialGroups.Sum(l => (long)l.Count);
        var result = new ConcurrentBag<DuplicateGroup>();
        Parallel.ForEach(partialGroups, parallel, group =>
        {
            long size = group[0].Length;
            if (size <= PartialBlock * 2)
            {
                Interlocked.Add(ref progress.Processed, group.Count);
                result.Add(new DuplicateGroup { Size = size, Hash = "≤128 KB", Files = group });
                return;
            }
            var byFull = new Dictionary<string, List<FsEntry>>();
            foreach (var f in group)
            {
                progress.CurrentPath = f.Path;
                LiveLog.Scan("SHA-256  " + f.Path);
                var h = FullHash(f.Path, ct);
                Interlocked.Increment(ref progress.Processed);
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

    private static List<FsEntry> CollapseHardLinks(List<FsEntry> files)
    {
        var seen = new HashSet<(uint, ulong)>();
        var list = new List<FsEntry>();
        foreach (var f in files)
            if (HardLinks.FileId(f.Path) is not { } id || seen.Add((id.Volume, id.Index))) list.Add(f);
        return list;
    }

    private static FileStream Open(string path) =>
        new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16, FileOptions.SequentialScan);

    private static string? PartialHash(string path, long length)
    {
        try
        {
            using var fs = Open(path);
            using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var buf = new byte[PartialBlock];
            int n = ReadFull(fs, buf);
            sha.AppendData(buf, 0, n);
            if (length > PartialBlock * 2)
            {
                fs.Seek(-PartialBlock, SeekOrigin.End);
                n = ReadFull(fs, buf);
                sha.AppendData(buf, 0, n);
            }
            else if (length > PartialBlock)
            {
                n = ReadFull(fs, buf);
                sha.AppendData(buf, 0, n);
            }
            return Convert.ToHexString(sha.GetHashAndReset());
        }
        catch (Exception ex) when (SafeWalker.IsIoNoise(ex)) { return null; }
    }

    private static string? FullHash(string path, CancellationToken ct)
    {
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 20, FileOptions.SequentialScan);
            using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var buf = new byte[1 << 20];
            int n;
            while ((n = fs.Read(buf, 0, buf.Length)) > 0)
            {
                ct.ThrowIfCancellationRequested();
                sha.AppendData(buf, 0, n);
            }
            return Convert.ToHexString(sha.GetHashAndReset());
        }
        catch (Exception ex) when (SafeWalker.IsIoNoise(ex)) { return null; }
    }

    private static int ReadFull(Stream s, byte[] buf)
    {
        int total = 0, n;
        while (total < buf.Length && (n = s.Read(buf, total, buf.Length - total)) > 0) total += n;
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
        foreach (var child in SafeWalker.ReadDirectory(root))
        {
            if (!child.IsDirectory || SafeWalker.IsReparsePoint(child.Attributes)) continue;
            if (ScanTuning.IsSkipped(child.Path)) continue;
            Visit(child.Path, ignoreJunk, exclusions, progress, result, ct);
        }
        result.Sort(StringComparer.OrdinalIgnoreCase);
        LiveLog.Done($"Done: {result.Count:N0} empty folders");
        return result;
    }

    /// <summary>Returns true if the folder is (recursively) empty</summary>
    private static bool Visit(string dir, bool ignoreJunk, IReadOnlyList<string> exclusions, FinderProgress progress,
        List<string> result, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        progress.CurrentPath = dir;
        Interlocked.Increment(ref progress.Scanned);
        LiveLog.Scan(dir);

        bool excludedOrSystem = LargeFileFinder.IsExcluded(dir, exclusions) || !PathSafety.CanUserDelete(dir, true, out _);

        var entries = SafeWalker.ReadDirectory(dir);
        bool empty = true;
        var emptyChildren = new List<string>();

        foreach (var e in entries)
        {
            if (SafeWalker.IsReparsePoint(e.Attributes)) { empty = false; continue; }
            if (e.IsDirectory && ScanTuning.IsSkipped(e.Path)) { empty = false; continue; }
            if (e.IsDirectory)
            {
                if (Visit(e.Path, ignoreJunk, exclusions, progress, result, ct)) emptyChildren.Add(e.Path);
                else empty = false;
            }
            else if (!(ignoreJunk && IsJunk(e.Name)))
            {
                empty = false;
            }
        }

        if (empty && !excludedOrSystem && IsAccessible(dir))
        {
            // whole subtree empty - the parent is enough
            result.RemoveAll(r => emptyChildren.Any(c => PathSafety.IsSameOrUnder(r, c)));
            result.Add(dir);
            LiveLog.Info("Empty  " + dir);
            return true;
        }

        // not empty (or protected) - keep its empty children
        return false;
    }

    private static bool IsJunk(string name) =>
        JunkFiles.Any(j => string.Equals(j, name, StringComparison.OrdinalIgnoreCase));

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
