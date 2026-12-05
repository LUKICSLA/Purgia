using System.Collections.Concurrent;
using Purgia.Core.IO;
using Purgia.Core.Util;

namespace Purgia.Core.Analysis;

public enum NodeKind { Directory, File, SmallFiles }

/// <summary>Node of the disk usage tree</summary>
public sealed class DirNode
{
    public required string Name { get; init; }
    public required string FullPath { get; init; }
    public NodeKind Kind { get; init; }
    public DirNode? Parent { get; init; }
    public long Size;
    public long FileCount;
    public long DirCount;
    public DateTime LastWriteUtc;
    public List<DirNode> Children { get; } = new();

    public bool IsDirectory => Kind == NodeKind.Directory;
    public double ShareOfParent => Parent is { Size: > 0 } p ? (double)Size / p.Size : 1.0;
}

public sealed class ExtensionStat
{
    public required string Extension { get; init; }
    public long Bytes;
    public long Count;
}

/// <summary>Live analysis state (read by a UI timer)</summary>
public sealed class AnalyzeProgress
{
    public long Files;
    public long Directories;
    public long Bytes;
    public volatile string CurrentPath = "";
}

public sealed class AnalyzeResult
{
    public required DirNode Root { get; init; }
    public required List<string> Skipped { get; init; }
    public required List<ExtensionStat> Extensions { get; init; }
    public TimeSpan Duration { get; init; }
}

/// <summary>Disk usage analyzer; small files are merged into one node</summary>
public static class DiskAnalyzer
{
    public static AnalyzeResult Analyze(string root, long groupSmallFilesBytes, AnalyzeProgress progress, CancellationToken ct)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        root = PathSafety.Normalize(root);
        LiveLog.Section($"Disk analysis: {root}");
        var exts = new ConcurrentDictionary<string, ExtensionStat>(StringComparer.OrdinalIgnoreCase);
        var skipped = new ConcurrentBag<string>();

        var rootNode = new DirNode { Name = root, FullPath = root, Kind = NodeKind.Directory };
        try { rootNode.LastWriteUtc = Directory.GetLastWriteTimeUtc(root); } catch { }

        Build(rootNode, 0, groupSmallFilesBytes, progress, exts, skipped, ct);

        var extList = exts.Values.OrderByDescending(e => e.Bytes).ToList();
        foreach (var s in skipped) LiveLog.Warn($"Skipped (virtualized)  {s}");
        LiveLog.Done($"Done: {ByteSize.Format(rootNode.Size)} in {rootNode.FileCount:N0} files in {sw.Elapsed.TotalSeconds:0.0} s");
        return new AnalyzeResult
        {
            Root = rootNode, Extensions = extList, Duration = sw.Elapsed,
            Skipped = skipped.OrderBy(s => s, StringComparer.OrdinalIgnoreCase).ToList(),
        };
    }

    private static void Build(DirNode node, int depth, long smallLimit, AnalyzeProgress progress,
        ConcurrentDictionary<string, ExtensionStat> exts, ConcurrentBag<string> skipped, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        progress.CurrentPath = node.FullPath;
        Interlocked.Increment(ref progress.Directories);
        LiveLog.Scan(node.FullPath);

        var entries = SafeWalker.ReadDirectory(node.FullPath);
        var subdirs = new List<DirNode>();
        long smallBytes = 0, smallCount = 0;
        DateTime smallNewest = DateTime.MinValue;

        foreach (var e in entries)
        {
            if (SafeWalker.IsReparsePoint(e.Attributes)) continue;

            if (e.IsDirectory)
            {
                if (ScanTuning.IsSkipped(e.Path))
                {
                    // virtualized folder - do not enter (see ScanTuning)
                    skipped.Add(e.Path);
                    node.Children.Add(new DirNode
                    {
                        Name = e.Name + " (skipped)", FullPath = e.Path, Kind = NodeKind.SmallFiles,
                        Parent = node, LastWriteUtc = e.LastWriteUtc,
                    });
                    continue;
                }
                var child = new DirNode { Name = e.Name, FullPath = e.Path, Kind = NodeKind.Directory, Parent = node, LastWriteUtc = e.LastWriteUtc };
                subdirs.Add(child);
                continue;
            }

            Interlocked.Increment(ref progress.Files);
            Interlocked.Add(ref progress.Bytes, e.Length);

            var ext = Path.GetExtension(e.Name);
            if (string.IsNullOrEmpty(ext)) ext = "(no extension)";
            var stat = exts.GetOrAdd(ext, x => new ExtensionStat { Extension = x });
            Interlocked.Add(ref stat.Bytes, e.Length);
            Interlocked.Increment(ref stat.Count);

            node.Size += e.Length;
            node.FileCount++;
            if (e.LastWriteUtc > node.LastWriteUtc) node.LastWriteUtc = e.LastWriteUtc;

            if (e.Length >= smallLimit)
            {
                node.Children.Add(new DirNode
                {
                    Name = e.Name, FullPath = e.Path, Kind = NodeKind.File, Parent = node,
                    Size = e.Length, FileCount = 1, LastWriteUtc = e.LastWriteUtc,
                });
            }
            else
            {
                smallBytes += e.Length;
                smallCount++;
                if (e.LastWriteUtc > smallNewest) smallNewest = e.LastWriteUtc;
            }
        }

        if (smallCount > 0)
        {
            node.Children.Add(new DirNode
            {
                Name = smallCount == 1 ? "‹1 smaller file›" : $"‹{smallCount} smaller files›",
                FullPath = node.FullPath, Kind = NodeKind.SmallFiles, Parent = node,
                Size = smallBytes, FileCount = smallCount, LastWriteUtc = smallNewest,
            });
        }

        // parallel only at the top level, so concurrency never exceeds ScanTuning.MaxThreads
        if (depth == 0 && ScanTuning.MaxThreads > 1 && subdirs.Count > 1)
        {
            Parallel.ForEach(subdirs, ScanTuning.Parallel(ct),
                d => Build(d, depth + 1, smallLimit, progress, exts, skipped, ct));
        }
        else
        {
            foreach (var d in subdirs) Build(d, depth + 1, smallLimit, progress, exts, skipped, ct);
        }

        foreach (var d in subdirs)
        {
            node.Size += d.Size;
            node.FileCount += d.FileCount;
            node.DirCount += 1 + d.DirCount;
            if (d.LastWriteUtc > node.LastWriteUtc) node.LastWriteUtc = d.LastWriteUtc;
            node.Children.Add(d);
        }

        node.Children.Sort((a, b) => b.Size.CompareTo(a.Size));
    }
}
