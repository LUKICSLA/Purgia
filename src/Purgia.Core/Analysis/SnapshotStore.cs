using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Purgia.Core.Analysis;

/// <summary>Folder sizes from a previous analysis</summary>
public sealed class Snapshot
{
    public DateTime CreatedUtc { get; set; }
    public string Root { get; set; } = "";
    /// <summary>Read from the file table: sees more folders than a normal walk</summary>
    public bool FromTable { get; set; }
    public Dictionary<string, long> Sizes { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

public sealed class GrowthItem
{
    public required string Path { get; init; }
    public long Before { get; init; }
    public long Now { get; init; }
    public long Delta => Now - Before;
}

public static class SnapshotStore
{
    public const int MaxDepth = 4;
    private const int MaxEntries = 30_000;

    public static string Folder { get; set; } = Path.Combine(Util.AppFolders.Data, "snapshots");

    /// <summary>A fast scan sees more folders than a normal walk, so each kind is compared only with itself</summary>
    private static string FileFor(string root, bool fromTable)
    {
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(root.ToLowerInvariant())))[..16];
        return Path.Combine(Folder, $"{hash}{(fromTable ? "-mft" : "")}.json");
    }

    /// <summary>Snapshot of an analysis (up to <see cref="MaxDepth"/>)</summary>
    public static Snapshot Create(DirNode root, bool fromTable = false)
    {
        var snap = new Snapshot { CreatedUtc = DateTime.UtcNow, Root = root.FullPath, FromTable = fromTable };
        var queue = new Queue<(DirNode Node, int Depth)>();
        queue.Enqueue((root, 0));
        while (queue.Count > 0 && snap.Sizes.Count < MaxEntries)
        {
            var (n, d) = queue.Dequeue();
            snap.Sizes[n.FullPath] = n.Size;
            if (d >= MaxDepth) continue;
            foreach (var c in n.Children)
                if (c.Kind == NodeKind.Directory) queue.Enqueue((c, d + 1));
        }
        return snap;
    }

    public static Snapshot? Load(string root, bool fromTable = false)
    {
        try
        {
            var f = FileFor(root, fromTable);
            if (!File.Exists(f)) return null;
            var s = JsonSerializer.Deserialize<Snapshot>(File.ReadAllText(f));
            if (s is null) return null;
            s.Sizes = new Dictionary<string, long>(s.Sizes, StringComparer.OrdinalIgnoreCase);
            return s;
        }
        catch { return null; }
    }

    public static void Save(Snapshot snap)
    {
        try
        {
            Directory.CreateDirectory(Folder);
            File.WriteAllText(FileFor(snap.Root, snap.FromTable), JsonSerializer.Serialize(snap));
        }
        catch { }
    }

    /// <summary>Folders that grew most (without parents grown by one child)</summary>
    public static List<GrowthItem> TopGrowth(Snapshot previous, Snapshot current, int count = 40, long minDelta = 1)
    {
        var items = new List<GrowthItem>();
        foreach (var (path, now) in current.Sizes)
        {
            long before = previous.Sizes.TryGetValue(path, out var b) ? b : 0;
            if (now - before >= minDelta) items.Add(new GrowthItem { Path = path, Before = before, Now = now });
        }
        // same growth as the child - keep the child
        items = items.OrderByDescending(i => i.Delta).Take(2000).ToList();
        bool OneChildGrew(GrowthItem i)
        {
            var below = i.Path.TrimEnd('\\', '/') + Path.DirectorySeparatorChar;
            foreach (var c in items)
            {
                if (c.Delta < i.Delta * 0.9) return false; // sorted - the rest grew even less
                if (c.Path.Length > i.Path.Length && c.Path.StartsWith(below, StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }
        var result = items.Where(i => !OneChildGrew(i))
            .OrderByDescending(i => i.Delta)
            .Take(count)
            .ToList();
        return result;
    }
}
