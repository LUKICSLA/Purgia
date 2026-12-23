using Purgia.Core.IO;
using Purgia.Core.Util;

namespace Purgia.Wpf.Services;

/// <summary>Deletes tool selections (Recycle Bin or permanent)</summary>
public static class FileOps
{
    public sealed record Item(string Path, bool IsDirectory, long Bytes);

    public sealed class Outcome
    {
        public List<Item> Deleted { get; } = new();
        public List<string> Errors { get; } = new();
        public long BytesFreed => Deleted.Sum(d => d.Bytes);
    }

    public static Outcome Delete(IReadOnlyList<Item> items, bool useRecycleBin, CancellationToken ct,
        Func<Item, bool>? verifyBeforeDelete = null)
    {
        var outcome = new Outcome();
        var allowed = new List<Item>();
        var exclusions = new PathFilter(App.Settings.Exclusions);
        foreach (var it in items)
        {
            if (exclusions.WhyKept(it.Path, it.IsDirectory) is { } kept)
            {
                outcome.Errors.Add($"{it.Path}: {kept}, skipped");
                continue;
            }
            if (!PathSafety.CanUserDelete(it.Path, it.IsDirectory, out var reason))
            {
                outcome.Errors.Add($"{it.Path}: {reason}, skipped");
                continue;
            }
            if (verifyBeforeDelete is not null && !verifyBeforeDelete(it))
            {
                outcome.Errors.Add($"{it.Path}: content changed, skipped");
                continue;
            }
            allowed.Add(it);
        }

        Log.Write($"=== Deleting {allowed.Count} items ({(useRecycleBin ? "to Recycle Bin" : "permanently")})");

        if (useRecycleBin)
        {
            // small batches - cancellable
            foreach (var chunk in allowed.Chunk(50))
            {
                if (ct.IsCancellationRequested) break;
                if (Deleter.SendToRecycleBin(chunk.Select(c => c.Path).ToList(), out var err))
                {
                    foreach (var c in chunk)
                        if (!File.Exists(c.Path) && !Directory.Exists(c.Path)) outcome.Deleted.Add(c);
                        else outcome.Errors.Add($"{c.Path}: could not move to the Recycle Bin");
                }
                else
                {
                    outcome.Errors.Add(err ?? "Recycle Bin error");
                    foreach (var c in chunk)
                        if (!File.Exists(c.Path) && !Directory.Exists(c.Path)) outcome.Deleted.Add(c);
                    break;
                }
            }
        }
        else
        {
            foreach (var it in allowed)
            {
                if (ct.IsCancellationRequested) break;
                var r = new DeleteResult();
                try
                {
                    if (it.IsDirectory) Deleter.DeleteDirectoryTree(it.Path, r, ct);
                    else Deleter.TryDeleteFile(it.Path, it.Bytes, r);
                }
                catch (OperationCanceledException) { }

                bool gone = it.IsDirectory ? !Directory.Exists(it.Path) : !File.Exists(it.Path);
                if (gone) outcome.Deleted.Add(it);
                else if (it.IsDirectory && r.BytesFreed > 0)
                {
                    outcome.Deleted.Add(it with { Bytes = r.BytesFreed });
                    outcome.Errors.Add($"{it.Path}: partially deleted ({r.FilesFailed} files are in use)");
                }
                else outcome.Errors.AddRange(r.Errors.Take(3));
            }
        }

        Log.Flush();
        return outcome;
    }

    public static string Summarize(Outcome o, bool recycle)
    {
        var s = $"{(recycle ? "Moved to Recycle Bin" : "Deleted")}: {o.Deleted.Count} items, {ByteSize.Format(o.BytesFreed)}.";
        if (o.Errors.Count > 0)
            s += $"\n\nSkipped ({o.Errors.Count}):\n" + string.Join("\n", o.Errors.Take(15)) + (o.Errors.Count > 15 ? "\n…" : "");
        return s;
    }
}
