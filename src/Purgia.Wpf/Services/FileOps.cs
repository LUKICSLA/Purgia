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
        /// <summary>Size of everything deleted</summary>
        public long Bytes => Deleted.Sum(d => d.Bytes) + _partly;
        private long _partly;
        /// <summary>Without what only moved to the Recycle Bin; that is counted when the bin is emptied</summary>
        public long BytesFreed { get; private set; }

        internal void Add(Item item, bool inBin)
        {
            Deleted.Add(item);
            if (!inBin) BytesFreed += item.Bytes;
        }

        /// <summary>A folder of which something is left stays in the list</summary>
        internal void AddPart(long bytes)
        {
            _partly += bytes;
            BytesFreed += bytes;
        }
    }

    /// <param name="verifyBeforeDelete">Asked right before each item (batch) is deleted</param>
    public static Outcome Delete(IReadOnlyList<Item> items, bool useRecycleBin, CancellationToken ct,
        Func<Item, CancellationToken, bool>? verifyBeforeDelete = null)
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
            allowed.Add(it);
        }

        bool Verified(Item it)
        {
            if (verifyBeforeDelete is null || verifyBeforeDelete(it, ct)) return true;
            outcome.Errors.Add($"{it.Path}: changed since the search, skipped");
            return false;
        }

        Log.Write($"=== Deleting {allowed.Count} items ({(useRecycleBin ? "to Recycle Bin" : "permanently")})");

        if (useRecycleBin)
        {
            // small batches - cancellable
            foreach (var batch in allowed.Chunk(50))
            {
                if (ct.IsCancellationRequested) break;
                List<Item> chunk;
                try { chunk = batch.Where(Verified).ToList(); }
                catch (OperationCanceledException) { break; }
                bool ok = Deleter.SendToRecycleBin(chunk.Select(c => c.Path).ToList(), out var err);
                foreach (var c in chunk)
                {
                    // Windows stops the whole batch at the first item it cannot move - try the rest one by one
                    if (!ok && !Gone(c) && err != Deleter.CancelledText && chunk.Count > 1 && !ct.IsCancellationRequested) Deleter.SendToRecycleBin(new[] { c.Path }, out err);
                    if (Gone(c)) outcome.Add(c, Deleter.StaysInRecycleBin(c.Path));
                    else outcome.Errors.Add($"{c.Path}: could not move to the Recycle Bin{(err is null ? "" : $" ({err})")}");
                }
                if (err == Deleter.CancelledText) break;
            }
        }
        else
        {
            foreach (var it in allowed)
            {
                if (ct.IsCancellationRequested) break;
                try { if (!Verified(it)) continue; }
                catch (OperationCanceledException) { break; }
                var r = new DeleteResult();
                try
                {
                    if (it.IsDirectory) Deleter.DeleteDirectoryTree(it.Path, r, ct);
                    else Deleter.TryDeleteFile(it.Path, it.Bytes, r);
                }
                catch (OperationCanceledException) { }

                if (Gone(it)) outcome.Add(it, inBin: false);
                else if (it.IsDirectory && r.BytesFreed > 0)
                {
                    outcome.AddPart(r.BytesFreed);
                    outcome.Errors.Add($"{it.Path}: partially deleted ({r.FilesFailed} files are in use)");
                }
                else outcome.Errors.AddRange(r.Errors.Take(3));
            }
        }

        Log.Flush();
        return outcome;
    }

    private static bool Gone(Item it) => !File.Exists(it.Path) && !Directory.Exists(it.Path);

    public static string Summarize(Outcome o, bool recycle)
    {
        var s = $"{(recycle ? "Moved to Recycle Bin" : "Deleted")}: {o.Deleted.Count} items, {ByteSize.Format(o.Bytes)}.";
        if (o.Errors.Count > 0)
            s += $"\n\nSkipped ({o.Errors.Count}):\n" + string.Join("\n", o.Errors.Take(15)) + (o.Errors.Count > 15 ? "\n…" : "");
        return s;
    }
}
