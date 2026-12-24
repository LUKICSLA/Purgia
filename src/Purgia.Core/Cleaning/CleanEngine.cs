using Purgia.Core.IO;
using Purgia.Core.Util;

namespace Purgia.Core.Cleaning;

public sealed class CleanOptions
{
    public int TempMinAgeHours { get; init; } = 24;
    public IReadOnlyList<string> Exclusions { get; init; } = Array.Empty<string>();

    /// <summary>Only sizes and counts are wanted, <see cref="CategoryScanResult.Files"/> may stay empty (much faster)</summary>
    public bool TotalsOnly { get; init; }

    private PathFilter? _filter;
    internal PathFilter Excluded => _filter ??= new PathFilter(Exclusions);

    public bool IsExcluded(string path) => Excluded.Contains(path);
}

public sealed class CategoryScanResult
{
    public required CleanCategory Category { get; init; }
    public List<FsEntry> Files { get; } = new();
    public long TotalBytes { get; set; }
    public long FileCount { get; set; }

    /// <summary>Running processes that probably hold files open</summary>
    public List<string> RunningProcesses { get; } = new();
}

public static class CleanEngine
{
    /// <summary>What can be deleted (deletes nothing)</summary>
    public static CategoryScanResult Scan(CleanCategory cat, CleanOptions options, CancellationToken ct = default,
        Action<string>? onDirectory = null)
    {
        var result = new CategoryScanResult { Category = cat };
        LiveLog.Section($"Analyzing: {cat.Name}");

        foreach (var p in cat.ProcessNames.Distinct(StringComparer.OrdinalIgnoreCase))
            if (RunningProcesses.Any(p)) result.RunningProcesses.Add(p);

        if (cat.Kind == CategoryKind.RecycleBin)
        {
            var (bytes, items) = Deleter.QueryRecycleBin();
            result.TotalBytes = bytes;
            result.FileCount = items;
            LiveLog.Done($"Recycle Bin: {items:N0} items, {ByteSize.Format(bytes)}");
            return result;
        }

        var limit = AgeLimit(cat, options);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (cat.Kind == CategoryKind.Discovered)
        {
            // re-check what the deep scan found: still there, still old enough
            foreach (var d in cat.Discovered)
            {
                ct.ThrowIfCancellationRequested();
                if (!seen.Add(d.Path)) continue;
                if (options.Exclusions.Count > 0 && options.IsExcluded(d.Path)) continue;
                FileInfo fi;
                try { fi = new FileInfo(d.Path); if (!fi.Exists) continue; }
                catch (Exception ex) when (SafeWalker.IsIoNoise(ex)) { continue; }
                var f = d with { Length = fi.Length, LastWriteUtc = fi.LastWriteTimeUtc };
                if (SafeWalker.Since(fi.CreationTimeUtc, fi.LastWriteTimeUtc) > limit) continue;
                result.Files.Add(f);
                result.TotalBytes += f.Length;
                result.FileCount++;
            }
            LiveLog.Done($"{cat.Name}: {result.FileCount:N0} files, {ByteSize.Format(result.TotalBytes)}");
            return result;
        }

        void Entered(string d) { onDirectory?.Invoke(d); LiveLog.Scan(d); }
        bool OldEnough(ref System.IO.Enumeration.FileSystemEntry e) => !(SafeWalker.Since(e.CreationTimeUtc.UtcDateTime, e.LastWriteTimeUtc.UtcDateTime) > limit);
        bool totals = options.TotalsOnly && CanCount(cat.Targets, options.Exclusions);

        foreach (var target in cat.Targets)
        {
            ct.ThrowIfCancellationRequested();
            if (!Directory.Exists(target.Directory)) continue;
            if (options.IsExcluded(target.Directory)) continue;

            if (totals)
            {
                var (bytes, count, _) = SafeWalker.Measure(target.Directory, target.Pattern, target.Recursive, limit, ct, Entered, options.Excluded);
                result.TotalBytes += bytes;
                result.FileCount += count;
                continue;
            }

            foreach (var f in SafeWalker.EnumerateFiles(target.Directory, target.Pattern, target.Recursive, ct, Entered, options.Excluded, OldEnough))
            {
                if (options.Exclusions.Count > 0 && options.IsExcluded(f.Path)) continue;
                if (!seen.Add(f.Path)) continue;

                result.Files.Add(f);
                result.TotalBytes += f.Length;
                result.FileCount++;
            }
        }
        foreach (var p in result.RunningProcesses) LiveLog.Warn($"{p} is running – its open files will be skipped");
        LiveLog.Done($"{cat.Name}: {result.FileCount:N0} files, {ByteSize.Format(result.TotalBytes)}");
        return result;
    }

    /// <summary>Newer files stay; null = the age does not matter</summary>
    private static DateTime? AgeLimit(CleanCategory cat, CleanOptions options) =>
        cat.MinAgeHours is > 0 ? DateTime.UtcNow.AddHours(-cat.MinAgeHours.Value)
        : cat.UseAgeFilter && options.TempMinAgeHours > 0 ? DateTime.UtcNow.AddHours(-options.TempMinAgeHours)
        : null;

    /// <summary>Files can be counted without their paths: no file belongs to two targets and nothing but whole folders is excluded</summary>
    private static bool CanCount(List<CleanTarget> targets, IReadOnlyList<string> exclusions)
    {
        if (exclusions.Any(File.Exists)) return false;
        var dirs = new List<string>(targets.Count);
        try { foreach (var t in targets) dirs.Add(PathSafety.Normalize(t.Directory)); }
        catch (Exception ex) when (SafeWalker.IsIoNoise(ex) || ex is NotSupportedException) { return false; }
        for (int a = 0; a < dirs.Count; a++)
            for (int b = 0; b < dirs.Count; b++)
                if (a != b && PathSafety.IsSameOrUnderNormalized(dirs[a], dirs[b])) return false;
        return true;
    }

    /// <summary>A category was cleaned, also when the cleanup was cancelled halfway</summary>
    public static event Action<CategoryScanResult, DeleteResult>? Cleaned;

    /// <summary>Deletes the scanned files permanently</summary>
    /// <param name="into">Filled while deleting, so a cancelled cleanup still knows what it freed</param>
    public static DeleteResult Clean(CategoryScanResult scan, CleanOptions options, CancellationToken ct = default,
        Action<string>? onFile = null, DeleteResult? into = null)
    {
        var result = into ?? new DeleteResult();
        try { CleanInto(result, scan, options, ct, onFile); }
        finally { Cleaned?.Invoke(scan, result); }
        return result;
    }

    private static void CleanInto(DeleteResult result, CategoryScanResult scan, CleanOptions options, CancellationToken ct, Action<string>? onFile)
    {
        var cat = scan.Category;
        Log.Write($"=== {cat.Name} ({cat.Id})");

        if (cat.Kind == CategoryKind.RecycleBin)
        {
            var (bytes, items) = Deleter.QueryRecycleBin(); // more may have been thrown in since the analysis
            if (Deleter.EmptyRecycleBin(out var err))
            {
                result.FilesDeleted = result.BinItems = items;
                result.BytesFreed = bytes;
            }
            else result.AddError($"Recycle Bin: {err}");
            return;
        }

        var targets = new PathFilter(cat.Targets.Select(t => t.Directory));
        // a folder found by the analysis can be a link to somewhere else by now; a target that is a link itself was so from the beginning
        var realTargets = new PathFilter(cat.Targets.Select(t => PathSafety.FinalPath(t.Directory) ?? t.Directory));
        string? checkedDir = null;
        bool dirIsReal = false;
        bool StillThere(string path)
        {
            var dir = Path.GetDirectoryName(path);
            if (dir != checkedDir)
            {
                dirIsReal = PathSafety.RealPath(path) is not { } real || realTargets.Contains(real);
                if (!dirIsReal) result.AddError($"The folder now leads somewhere else, skipped: {dir}");
                checkedDir = dir;
            }
            return dirIsReal;
        }

        var limit = AgeLimit(cat, options);
        int i = 0;
        foreach (var f in scan.Files)
        {
            ct.ThrowIfCancellationRequested();
            if ((++i & 63) == 0) onFile?.Invoke(f.Path);

            // safety net: the file must still be inside one of the category targets
            // (deep scan: exactly one of the files it found, never in a system area)
            if (cat.Kind == CategoryKind.Discovered)
            {
                if (!cat.WasDiscovered(f.Path) || !PathSafety.CanUserDelete(f.Path, false, out _)) continue;
            }
            else if (!targets.Contains(f.Path) || !StillThere(f.Path)) continue;

            // the analysis may be hours old: an exclusion can be new, the file can be in use again
            if (options.Exclusions.Count > 0 && options.IsExcluded(f.Path)) continue;
            long length = f.Length;
            try
            {
                var now = new FileInfo(f.Path);
                if (!now.Exists || SafeWalker.Since(now.CreationTimeUtc, now.LastWriteTimeUtc) > limit) continue;
                length = now.Length;
            }
            catch (Exception ex) when (SafeWalker.IsIoNoise(ex)) { if (limit is not null) continue; }
            Deleter.TryDeleteFile(f.Path, length, result, cat.Kind == CategoryKind.Discovered ? null : realTargets);
        }

        foreach (var t in cat.Targets.Where(t => t.RemoveEmptyDirs && t.Recursive))
        {
            ct.ThrowIfCancellationRequested();
            if (options.IsExcluded(t.Directory)) continue;
            Deleter.RemoveEmptyDirectories(t.Directory, includeRoot: false, result, limit, ct, options.Excluded);
        }

        Log.Write($"--- freed {ByteSize.Format(result.BytesFreed)}, deleted {result.FilesDeleted}, skipped {result.FilesFailed}");
        Log.Flush();
    }
}
