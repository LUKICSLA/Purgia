using System.ComponentModel;
using Purgia.Core.Util;

namespace Purgia.Core.Defrag;

public static partial class Defragmenter
{
    /// <summary>Free runs (start, length) in ascending order</summary>
    public static List<(long Start, long Length)> FreeRuns(byte[] bits, long clusters)
    {
        var runs = new List<(long, long)>();
        long start = -1;
        for (long l = 0; l < clusters; l++)
        {
            if ((l & 7) == 0 && l + 8 <= clusters)
            {
                byte b = bits[l >> 3];
                if (b == 0xFF)
                {
                    if (start >= 0) { runs.Add((start, l - start)); start = -1; }
                    l += 7;
                    continue;
                }
                if (b == 0 && start >= 0) { l += 7; continue; }
            }
            bool used = (bits[l >> 3] & (1 << (int)(l & 7))) != 0;
            if (used) { if (start >= 0) { runs.Add((start, l - start)); start = -1; } }
            else if (start < 0) start = l;
        }
        if (start >= 0) runs.Add((start, clusters - start));
        return runs;
    }

    /// <summary>Largest free run in clusters</summary>
    public static long LargestFreeRun(byte[] bits, long clusters)
    {
        long best = 0;
        foreach (var r in FreeRuns(bits, clusters)) best = Math.Max(best, r.Length);
        return best;
    }

    /// <summary>File placement used by the free space planner</summary>
    public readonly record struct PlacedFile(int Id, long Start, long Clusters, long End = 0)
    {
        /// <summary>First cluster after the file (its highest extent)</summary>
        public long Last => End > 0 ? End : Start + Clusters;
    }

    /// <summary>Plans moves of files to the end of the drive (largest file gets the very end); a file only moves behind its current position</summary>
    public static List<(int Id, long Target)> PlanMoveToEnd(byte[] bits, long clusters, IEnumerable<PlacedFile> files, (long Start, long End)? reserved = null)
    {
        var masked = (byte[])bits.Clone();
        if (reserved is { } z) MarkUsed(masked, clusters, z.Start, z.End - z.Start);
        var runs = FreeRuns(masked, clusters);
        var plan = new List<(int, long)>();
        foreach (var f in files.Where(f => f.Clusters > 0).OrderByDescending(f => f.Clusters))
        {
            for (int i = runs.Count - 1; i >= 0; i--)
            {
                var (start, len) = runs[i];
                if (len < f.Clusters) continue;
                long target = start + len - f.Clusters; // flush with the end of the free run
                if (target < f.Last) break; // runs further down only lead backwards
                plan.Add((f.Id, target));
                runs[i] = (start, len - f.Clusters);
                break;
            }
        }
        return plan;
    }

    /// <summary>Plans moves that pack files towards the start of the drive (first fit, farthest file first)</summary>
    public static List<(int Id, long Target)> PlanConsolidation(byte[] bits, long clusters, IEnumerable<PlacedFile> files,
        (long Start, long End)? reserved = null)
    {
        var masked = (byte[])bits.Clone();
        if (reserved is { } z) MarkUsed(masked, clusters, z.Start, z.End - z.Start);
        var runs = FreeRuns(masked, clusters);
        var plan = new List<(int, long)>();
        int first = 0;
        foreach (var f in files.Where(f => f.Clusters > 0).OrderByDescending(f => f.Start))
        {
            while (first < runs.Count && runs[first].Length == 0) first++;
            for (int i = first; i < runs.Count; i++)
            {
                var (start, len) = runs[i];
                // only move down and never onto its own clusters
                if (start + f.Clusters > f.Start) break;
                if (len < f.Clusters) continue;
                plan.Add((f.Id, start));
                runs[i] = (start + f.Clusters, len - f.Clusters);
                break;
            }
        }
        return plan;
    }

    private static void MarkUsed(byte[] bits, long clusters, long from, long count)
    {
        for (long c = Math.Max(0, from); c < Math.Min(clusters, from + count); c++) bits[c >> 3] |= (byte)(1 << (int)(c & 7));
    }

    /// <summary>What moving files does besides: the user has to know it before</summary>
    /// <param name="restorePoints">Restore points on the drive, null = not known</param>
    public static string SideEffects(int? restorePoints) => "Moved files overwrite free space, so files deleted earlier can hardly be recovered afterwards." + restorePoints switch
    {
        0 => "",
        null => " Restore points on this drive need more space while files are moved, and Windows may delete the older ones, together with the previous versions of files in them.",
        1 => " This drive has 1 restore point. It needs more space while files are moved, and Windows may delete it, together with the previous versions of files in it.",
        { } n => $" This drive has {n} restore points. They need more space while files are moved, and Windows may delete the older ones, together with the previous versions of files in them.",
    };

    /// <summary>Packs files towards the start so free space forms one large block (admin)</summary>
    /// <param name="onMoved">Number of files moved so far, also of use after a cancel</param>
    public static int ConsolidateFreeSpace(string drive, long maxFileBytes, IProgress<string>? progress, CancellationToken ct, Action<int>? onMoved = null)
    {
        drive = drive[..2];
        LiveLog.Section($"Consolidating free space on {drive}");
        EnableManageVolumePrivilege();
        using var vol = OpenVolume(drive, Native.GENERIC_READ);
        var zone = GetMftZone(vol);
        var (bits, clusters) = ReadVolumeBitmap(drive);
        long firstFree = FindFreeRun(bits, clusters, 1);
        int clusterSize = GetClusterSize(drive, clusters);

        // files placed after the first gap are candidates
        var paths = new List<string>();
        var files = new List<PlacedFile>();
        foreach (var f in PlacedFiles(drive, clusterSize, maxFileBytes, progress, ct))
        {
            if (firstFree < 0 || f.Start < firstFree) continue;
            files.Add(new PlacedFile(paths.Count, f.Start, f.Clusters));
            paths.Add(f.Path);
        }
        LiveLog.Info($"Files after the first gap: {files.Count:N0}");

        int moved = 0;
        for (int pass = 0; pass < 3; pass++)
        {
            ct.ThrowIfCancellationRequested();
            if (pass > 0) (bits, clusters) = ReadVolumeBitmap(drive); // freed clusters become usable
            var plan = PlanConsolidation(bits, clusters, files, zone);
            if (plan.Count == 0) break;
            int movedInPass = 0;
            foreach (var (id, target) in plan)
            {
                ct.ThrowIfCancellationRequested();
                progress?.Report(paths[id]);
                try
                {
                    using var file = OpenFile(paths[id]);
                    if (file.IsInvalid) continue;
                    var ext = GetExtents(file).Where(e => e.Lcn >= 0).ToList();
                    // skip files that changed since the plan
                    if (ext.Count == 0 || ext.Min(e => e.Lcn) != files[id].Start || ext.Sum(e => e.Length) != files[id].Clusters) continue;
                    if (!MoveExtentsTo(vol, file, ext, target, out _)) continue;
                    ext = GetExtents(file).Where(e => e.Lcn >= 0).ToList();
                    files[id] = files[id] with { Start = ext.Count > 0 ? ext.Min(e => e.Lcn) : target };
                    movedInPass++;
                    onMoved?.Invoke(moved + movedInPass);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Win32Exception) { }
            }
            moved += movedInPass;
            LiveLog.Info($"Pass {pass + 1}: moved {movedInPass:N0} files");
            if (movedInPass == 0) break;
        }
        Log.Write($"CONSOLIDATE {drive}: moved {moved} files");
        LiveLog.Done($"Moved {moved:N0} files towards the start of the drive");
        return moved;
    }

    /// <summary>Moves files of at least <paramref name="minFileBytes"/> to the end of the drive (admin); returns how many moved</summary>
    public static int MoveLargeFilesToEnd(string drive, long minFileBytes, IProgress<string>? progress, CancellationToken ct, Action<int>? onMoved = null)
    {
        drive = drive[..2];
        LiveLog.Section($"Moving files over {ByteSize.Format(minFileBytes)} to the end of {drive}");
        EnableManageVolumePrivilege();
        using var vol = OpenVolume(drive, Native.GENERIC_READ);
        var zone = GetMftZone(vol);
        var (bits, clusters) = ReadVolumeBitmap(drive);

        var paths = new List<string>();
        var files = new List<PlacedFile>();
        foreach (var f in PlacedFiles(drive, minFileBytes, long.MaxValue, progress, ct))
        {
            files.Add(new PlacedFile(paths.Count, f.Start, f.Clusters, f.End));
            paths.Add(f.Path);
        }
        LiveLog.Info($"Large files: {files.Count:N0}");

        int moved = 0;
        foreach (var (id, target) in PlanMoveToEnd(bits, clusters, files, zone))
        {
            ct.ThrowIfCancellationRequested();
            progress?.Report(paths[id]);
            try
            {
                using var file = OpenFile(paths[id]);
                if (file.IsInvalid) continue;
                var ext = GetExtents(file).Where(e => e.Lcn >= 0).ToList();
                // skip files that changed since the plan
                if (ext.Count == 0 || ext.Min(e => e.Lcn) != files[id].Start || ext.Sum(e => e.Length) != files[id].Clusters) continue;
                if (MoveExtentsTo(vol, file, ext, target, out _)) onMoved?.Invoke(++moved);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Win32Exception) { }
        }
        Log.Write($"LARGE TO END {drive}: moved {moved} files");
        LiveLog.Done($"Moved {moved:N0} large files to the end of the drive");
        return moved;
    }

    public static int GetClusterSize(string drive, long clusters)
    {
        try { return clusters > 0 ? (int)Math.Max(512, new DriveInfo(drive).TotalSize / clusters) : 4096; }
        catch { return 4096; }
    }

    /// <summary>Defragments every fragmented file on the drive, optionally consolidates free space (admin)</summary>
    /// <param name="into">Filled as it goes, so the caller knows what was done before a cancel</param>
    public static DefragRunResult DefragmentDrive(string drive, DefragOptions options, IProgress<string>? progress, CancellationToken ct, DefragRunResult? into = null)
    {
        drive = drive[..2];
        var result = into ?? new DefragRunResult();
        var (bits, clusters) = ReadVolumeBitmap(drive);
        result.ClusterSize = GetClusterSize(drive, clusters);
        result.LargestFreeBefore = LargestFreeRun(bits, clusters);

        var report = Analyze(drive + "\\", 0, int.MaxValue, progress, ct);
        var todo = report.Files
            .Where(f => f.Fragments >= options.MinFragments && f.Size <= options.MaxFileSize)
            .OrderBy(f => f.Size) // small first - more files fit into the free gaps
            .ToList();
        result.Candidates = todo.Count;
        LiveLog.Section($"Defragmenting {todo.Count:N0} files on {drive}");
        var map = new FreeSpaceMap();
        foreach (var f in todo)
        {
            ct.ThrowIfCancellationRequested();
            progress?.Report(f.Path);
            result.FragmentsBefore += f.Fragments;
            try
            {
                int after = DefragmentFile(f.Path, ct, map);
                result.FragmentsAfter += after;
                if (after < f.Fragments) result.Defragmented++;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                result.FragmentsAfter += f.Fragments;
                result.Failed++;
                if (result.Errors.Count < 50) result.Errors.Add($"{System.IO.Path.GetFileName(f.Path)}: {ex.Message}");
            }
        }

        // large files first leave the middle free, then the rest is packed to the start
        if (options.MoveLargeToEnd)
            result.MovedToEnd = MoveLargeFilesToEnd(drive, options.MaxConsolidateFileSize, progress, ct, n => result.MovedToEnd = n);
        if (options.ConsolidateFreeSpace)
            result.MovedForFreeSpace = ConsolidateFreeSpace(drive, options.MaxConsolidateFileSize, progress, ct, n => result.MovedForFreeSpace = n);

        (bits, clusters) = ReadVolumeBitmap(drive);
        result.LargestFreeAfter = LargestFreeRun(bits, clusters);
        Log.Write($"DEFRAG DRIVE {drive}: {result.Defragmented}/{result.Candidates} files, {result.FragmentsBefore} -> {result.FragmentsAfter} fragments");
        LiveLog.Done($"Defragmented {result.Defragmented:N0} of {result.Candidates:N0} files");
        return result;
    }
}
