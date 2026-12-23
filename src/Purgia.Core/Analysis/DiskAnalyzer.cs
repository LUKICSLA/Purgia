using System.Collections.Concurrent;
using System.IO.Enumeration;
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

    /// <summary>Totals of the files of one extension in one folder</summary>
    private struct ExtSum { public string Extension; public long Bytes, Count; }

    private static void Build(DirNode node, int depth, long smallLimit, AnalyzeProgress progress,
        ConcurrentDictionary<string, ExtensionStat> exts, ConcurrentBag<string> skipped, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        progress.CurrentPath = node.FullPath;
        Interlocked.Increment(ref progress.Directories);
        LiveLog.Scan(node.FullPath);

        var subdirs = new List<DirNode>();
        long smallBytes = 0, smallCount = 0, bytes = 0, count = 0;
        DateTime smallNewest = DateTime.MinValue, newest = node.LastWriteUtc;
        var extSums = new List<ExtSum>();

        // Only folders and big files become nodes, so names and paths of the other files (most of a disk) are never created
        bool Visit(ref FileSystemEntry e)
        {
            if (SafeWalker.IsReparsePoint(e.Attributes)) return false;
            if (e.IsDirectory)
            {
                string path = e.ToFullPath(), name = e.FileName.ToString();
                var written = e.LastWriteTimeUtc.UtcDateTime;
                if (ScanTuning.IsSkipped(path))
                {
                    // virtualized folder - do not enter (see ScanTuning)
                    skipped.Add(path);
                    node.Children.Add(new DirNode
                    {
                        Name = name + " (skipped)", FullPath = path, Kind = NodeKind.SmallFiles,
                        Parent = node, LastWriteUtc = written,
                    });
                }
                else subdirs.Add(new DirNode { Name = name, FullPath = path, Kind = NodeKind.Directory, Parent = node, LastWriteUtc = written });
                return false;
            }

            long length = e.Length;
            var lastWrite = e.LastWriteTimeUtc.UtcDateTime;
            bytes += length;
            count++;
            if (lastWrite > newest) newest = lastWrite;
            AddExtension(extSums, Path.GetExtension(e.FileName), length);

            if (length >= smallLimit)
            {
                node.Children.Add(new DirNode
                {
                    Name = e.FileName.ToString(), FullPath = e.ToFullPath(), Kind = NodeKind.File, Parent = node,
                    Size = length, FileCount = 1, LastWriteUtc = lastWrite,
                });
            }
            else
            {
                smallBytes += length;
                smallCount++;
                if (lastWrite > smallNewest) smallNewest = lastWrite;
            }
            return false; // nothing to return - everything was handled here
        }
        SafeWalker.VisitDirectory(node.FullPath, Visit);

        node.Size += bytes;
        node.FileCount += count;
        node.LastWriteUtc = newest;
        Interlocked.Add(ref progress.Files, count);
        Interlocked.Add(ref progress.Bytes, bytes);
        foreach (var x in extSums)
        {
            var stat = exts.GetOrAdd(x.Extension, n => new ExtensionStat { Extension = n });
            Interlocked.Add(ref stat.Bytes, x.Bytes);
            Interlocked.Add(ref stat.Count, x.Count);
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

    private static void AddExtension(List<ExtSum> sums, ReadOnlySpan<char> ext, long length)
    {
        if (ext.IsEmpty) ext = "(no extension)";
        var span = System.Runtime.InteropServices.CollectionsMarshal.AsSpan(sums);
        for (int i = 0; i < span.Length; i++) // a folder has only a few kinds of files
        {
            if (!ext.Equals(span[i].Extension, StringComparison.OrdinalIgnoreCase)) continue;
            span[i].Bytes += length;
            span[i].Count++;
            return;
        }
        sums.Add(new ExtSum { Extension = ext.ToString(), Bytes = length, Count = 1 });
    }
}
