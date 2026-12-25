using System.Security.Cryptography;
using Purgia.Core.Util;

namespace Purgia.Core.Recovery;

/// <summary>Thumbnail found inside a Windows thumbnail cache</summary>
public sealed record ThumbItem(string CacheFile, long Offset, long Length, string Extension);

/// <summary>Windows keeps previews of viewed photos and videos in thumbcache_*.db - they stay there after the originals are deleted</summary>
public static class ThumbCache
{
    public static string DefaultFolder => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "Windows", "Explorer");

    private static readonly byte[][] Signatures =
    {
        new byte[] { 0xFF, 0xD8, 0xFF },
        new byte[] { 0x89, (byte)'P', (byte)'N', (byte)'G' },
        new byte[] { (byte)'B', (byte)'M' },
    };

    /// <summary>Cache files (thumbcache_*.db, iconcache excluded)</summary>
    public static List<string> CacheFiles(string folder) =>
        Directory.Exists(folder)
            ? Directory.EnumerateFiles(folder, "thumbcache_*.db").Where(f => !f.EndsWith("_idx.db", StringComparison.OrdinalIgnoreCase)).OrderBy(f => f).ToList()
            : new List<string>();

    /// <summary>Reads a cache that Explorer may keep open</summary>
    public static byte[] ReadShared(string path)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var data = new byte[fs.Length];
        fs.ReadExactly(data);
        return data;
    }

    /// <summary>Images embedded in one cache file (any thumbcache version - found by their own structure)</summary>
    public static List<ThumbItem> Find(string cacheFile, byte[] data, CancellationToken ct = default)
    {
        var list = new List<ThumbItem>();
        // next occurrence of each signature - recomputed only after it was passed
        var nextAt = Enumerable.Repeat(-2L, Signatures.Length).ToArray(); // -2 = not searched yet, -1 = none left
        long pos = 0;
        while (pos < data.Length)
        {
            ct.ThrowIfCancellationRequested();
            long next = -1;
            for (int k = 0; k < Signatures.Length; k++)
            {
                if (nextAt[k] == -2 || nextAt[k] >= 0 && nextAt[k] < pos)
                {
                    int i = data.AsSpan((int)pos).IndexOf(Signatures[k]);
                    nextAt[k] = i < 0 ? -1 : pos + i;
                }
                if (nextAt[k] >= 0 && (next < 0 || nextAt[k] < next)) next = nextAt[k];
            }
            if (next < 0) break;
            var hit = CarveFormats.TryCarve(CarveReader.FromBytes(data, next));
            if (hit is { } h && h.Length >= 64 && h.Extension is "jpg" or "png" or "bmp")
            {
                list.Add(new ThumbItem(cacheFile, next, h.Length, h.Extension));
                pos = next + h.Length;
            }
            else pos = next + 1;
        }
        return list;
    }

    /// <summary>Extracts every distinct thumbnail of all caches into the folder; returns how many were saved</summary>
    public static int ExtractAll(string cacheFolder, string targetFolder, IProgress<string>? progress, CancellationToken ct)
    {
        Directory.CreateDirectory(targetFolder);
        var seen = new HashSet<string>();
        int saved = 0;
        LiveLog.Section($"Thumbnail cache: {cacheFolder}");
        foreach (var cache in CacheFiles(cacheFolder))
        {
            ct.ThrowIfCancellationRequested();
            progress?.Report(Path.GetFileName(cache));
            byte[] data;
            try { data = ReadShared(cache); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                LiveLog.Warn($"{Path.GetFileName(cache)}: {ex.Message}");
                continue;
            }
            var size = Path.GetFileNameWithoutExtension(cache).Replace("thumbcache_", "");
            int inFile = 0;
            foreach (var t in Find(cache, data, ct))
            {
                var bytes = data.AsSpan((int)t.Offset, (int)t.Length);
                var hash = Convert.ToHexString(SHA256.HashData(bytes))[..16];
                if (!seen.Add(hash)) continue;
                File.WriteAllBytes(Path.Combine(targetFolder, $"{size}_{++inFile:D5}_{hash[..8].ToLowerInvariant()}.{t.Extension}"), bytes.ToArray());
                saved++;
            }
            if (inFile > 0) LiveLog.Done($"{Path.GetFileName(cache)}: {inFile:N0} thumbnails");
        }
        Log.Write($"THUMBCACHE {cacheFolder} -> {targetFolder}: {saved} thumbnails");
        ActivityStore.Count(ActivityCounter.ThumbnailsSaved, saved);
        return saved;
    }
}
