using System.Numerics;
using Purgia.Core.IO;
using Purgia.Core.Util;

namespace Purgia.Core.Analysis;

/// <summary>Visually similar images</summary>
public sealed class SimilarImageGroup
{
    public required List<FsEntry> Files { get; init; }
    /// <summary>Max Hamming distance to the first image (0 = identical)</summary>
    public int MaxDistance { get; init; }
}

/// <summary>Similar photos via dHash (survives resizing and recompression)</summary>
public static class SimilarImageFinder
{
    public static readonly HashSet<string> ImageExtensions = new(StringComparer.OrdinalIgnoreCase)
        { ".jpg", ".jpeg", ".png", ".bmp", ".gif", ".tif", ".tiff", ".webp", ".heic", ".heif" };

    /// <summary>dHash from 9*8 grey pixels (row by row, 72 bytes)</summary>
    public static ulong DHash(ReadOnlySpan<byte> gray9x8)
    {
        if (gray9x8.Length < 72) throw new ArgumentException("72 pixels (9×8) expected.", nameof(gray9x8));
        ulong h = 0;
        int bit = 0;
        for (int y = 0; y < 8; y++)
            for (int x = 0; x < 8; x++, bit++)
                if (gray9x8[y * 9 + x] < gray9x8[y * 9 + x + 1]) h |= 1UL << bit;
        return h;
    }

    public static int Distance(ulong a, ulong b) => BitOperations.PopCount(a ^ b);

    /// <param name="hasher">dHash of a file, null if not decodable</param>
    /// <param name="maxDistance">0-7; ~6 = same picture</param>
    public static List<SimilarImageGroup> Find(string root, long minBytes, IReadOnlyList<string> exclusions,
        Func<string, ulong?> hasher, int maxDistance, FinderProgress progress, CancellationToken ct)
    {
        progress.Phase = "Scanning images";
        LiveLog.Section($"Similar photos: {root}");
        var excluded = new PathFilter(exclusions);
        var images = new List<FsEntry>();
        foreach (var f in SafeWalker.EnumerateFiles(root, "*", true, ct, d => { progress.CurrentPath = d; LiveLog.Scan(d); }, excluded))
        {
            Interlocked.Increment(ref progress.Scanned);
            if (f.Length < Math.Max(1, minBytes) || !ImageExtensions.Contains(Path.GetExtension(f.Path))) continue;
            if (excluded.Contains(f.Path)) continue;
            images.Add(f);
        }

        progress.Phase = "Computing image fingerprints";
        progress.Processed = 0;
        progress.Total = images.Count;
        LiveLog.Info($"Images: {images.Count:N0}");
        var hashes = new ulong?[images.Count];
        Parallel.For(0, images.Count, ScanTuning.Parallel(ct), i =>
        {
            progress.CurrentPath = images[i].Path;
            try { hashes[i] = hasher(images[i].Path); }
            catch { hashes[i] = null; }
            Interlocked.Increment(ref progress.Processed);
        });

        progress.Phase = "Comparing";
        var items = Enumerable.Range(0, images.Count).Where(i => hashes[i] is not null).Select(i => (Entry: images[i], Hash: hashes[i]!.Value)).ToList();
        var groups = Group(items.Select(x => x.Hash).ToList(), maxDistance);
        var result = groups
            .Select(g => new SimilarImageGroup
            {
                Files = g.Select(i => items[i].Entry).ToList(),
                MaxDistance = g.Skip(1).Select(i => Distance(items[g[0]].Hash, items[i].Hash)).DefaultIfEmpty(0).Max(),
            })
            .OrderByDescending(g => g.Files.Sum(f => f.Length) - g.Files.Max(f => f.Length))
            .ToList();
        LiveLog.Done($"Done: {result.Count:N0} groups of similar photos ({result.Sum(g => g.Files.Count):N0} images)");
        return result;
    }

    /// <summary>Groups hashes within <paramref name="maxDistance"/> (<= 7); pigeonhole: similar hashes share a byte</summary>
    public static List<List<int>> Group(IReadOnlyList<ulong> hashes, int maxDistance)
    {
        maxDistance = Math.Clamp(maxDistance, 0, 7);
        int n = hashes.Count;
        var parent = Enumerable.Range(0, n).ToArray();
        int FindRoot(int x) { while (parent[x] != x) x = parent[x] = parent[parent[x]]; return x; }

        for (int block = 0; block < 8; block++)
        {
            var buckets = new Dictionary<byte, List<int>>();
            for (int i = 0; i < n; i++)
            {
                byte key = (byte)(hashes[i] >> (block * 8));
                if (!buckets.TryGetValue(key, out var l)) buckets[key] = l = new List<int>();
                l.Add(i);
            }
            foreach (var l in buckets.Values)
                for (int a = 0; a < l.Count; a++)
                    for (int b = a + 1; b < l.Count; b++)
                        if (Distance(hashes[l[a]], hashes[l[b]]) <= maxDistance)
                        {
                            int ra = FindRoot(l[a]), rb = FindRoot(l[b]);
                            if (ra != rb) parent[ra] = rb;
                        }
        }
        return Enumerable.Range(0, n).GroupBy(FindRoot).Where(g => g.Count() > 1).Select(g => g.ToList()).ToList();
    }
}
