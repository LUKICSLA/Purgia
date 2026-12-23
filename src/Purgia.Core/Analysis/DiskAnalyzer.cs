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
    /// <summary>Read from the file table of the drive; includes folders a normal user can't open</summary>
    public bool FromTable { get; init; }
}

/// <summary>Disk usage analyzer; small files are merged into one node</summary>
public static class DiskAnalyzer
{
    /// <param name="table">Ready index and the record of the root folder (tests); normally opened here when it is possible</param>
    public static AnalyzeResult Analyze(string root, long groupSmallFilesBytes, AnalyzeProgress progress, CancellationToken ct,
        (MftIndex Index, int Folder)? table = null)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        root = PathSafety.Normalize(root);
        LiveLog.Section($"Disk analysis: {root}");
        var exts = new ConcurrentDictionary<string, ExtensionStat>(StringComparer.OrdinalIgnoreCase);
        var skipped = new ConcurrentBag<string>();

        var rootNode = new DirNode { Name = root, FullPath = root, Kind = NodeKind.Directory };
        try { rootNode.LastWriteUtc = Directory.GetLastWriteTimeUtc(root); } catch { }

        if (table is null && MftIndex.TryOpen(root, out int folder,
                (done, all) => progress.CurrentPath = MftIndex.Status(done, all), ct) is { } index)
            table = (index, folder);
        if (table is { } t) BuildFromTable(rootNode, t.Folder, t.Index, groupSmallFilesBytes, progress, exts, ct);
        else Build(rootNode, 0, groupSmallFilesBytes, progress, exts, skipped, ct);

        var extList = exts.Values.OrderByDescending(e => e.Bytes).ToList();
        foreach (var s in skipped) LiveLog.Warn($"Skipped (virtualized)  {s}");
        LiveLog.Done($"Done: {ByteSize.Format(rootNode.Size)} in {rootNode.FileCount:N0} files in {sw.Elapsed.TotalSeconds:0.0} s");
        return new AnalyzeResult
        {
            Root = rootNode, Extensions = extList, Duration = sw.Elapsed, FromTable = table is not null,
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
        var tally = new Tally(node, smallLimit);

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
            }
            else tally.File(e.FileName, e.Length, e.LastWriteTimeUtc.UtcDateTime);
            return false; // nothing to return - everything was handled here
        }
        SafeWalker.VisitDirectory(node.FullPath, Visit);
        tally.Finish(progress, exts);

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

        Join(node, subdirs);
    }

    /// <summary>The same tree from the file table. It is read without entering folders, so virtualized ones are safe here and nothing is skipped</summary>
    private static void BuildFromTable(DirNode node, int record, MftIndex index, long smallLimit, AnalyzeProgress progress,
        ConcurrentDictionary<string, ExtensionStat> exts, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        progress.CurrentPath = node.FullPath;
        Interlocked.Increment(ref progress.Directories);

        var subdirs = new List<DirNode>();
        var records = new List<int>();
        var tally = new Tally(node, smallLimit);
        foreach (var n in index.Children(record))
        {
            if (index.IsLink(n)) continue;
            if (index.IsDirectory(n))
            {
                var name = index.Name(n).ToString();
                subdirs.Add(new DirNode { Name = name, FullPath = Path.Join(node.FullPath, name), Kind = NodeKind.Directory, Parent = node, LastWriteUtc = index.WrittenUtc(n) });
                records.Add(index.Record(n));
            }
            else tally.File(index.Name(n), index.Size(n), index.WrittenUtc(n));
        }
        tally.Finish(progress, exts);
        for (int i = 0; i < subdirs.Count; i++) BuildFromTable(subdirs[i], records[i], index, smallLimit, progress, exts, ct);
        Join(node, subdirs);
    }

    private static void Join(DirNode node, List<DirNode> subdirs)
    {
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

    /// <summary>Adds up the files of one folder; only big ones get a node</summary>
    private sealed class Tally(DirNode node, long smallLimit)
    {
        private readonly List<ExtSum> _extensions = new();
        private long _smallBytes, _smallCount, _bytes, _count;
        private DateTime _smallNewest = DateTime.MinValue, _newest = node.LastWriteUtc;

        public void File(ReadOnlySpan<char> name, long length, DateTime written)
        {
            _bytes += length;
            _count++;
            if (written > _newest) _newest = written;
            AddExtension(_extensions, Path.GetExtension(name), length);
            if (length >= smallLimit)
            {
                node.Children.Add(new DirNode
                {
                    Name = name.ToString(), FullPath = Path.Join(node.FullPath, name), Kind = NodeKind.File, Parent = node,
                    Size = length, FileCount = 1, LastWriteUtc = written,
                });
                return;
            }
            _smallBytes += length;
            _smallCount++;
            if (written > _smallNewest) _smallNewest = written;
        }

        public void Finish(AnalyzeProgress progress, ConcurrentDictionary<string, ExtensionStat> exts)
        {
            node.Size += _bytes;
            node.FileCount += _count;
            node.LastWriteUtc = _newest;
            Interlocked.Add(ref progress.Files, _count);
            Interlocked.Add(ref progress.Bytes, _bytes);
            foreach (var x in _extensions)
            {
                var stat = exts.GetOrAdd(x.Extension, n => new ExtensionStat { Extension = n });
                Interlocked.Add(ref stat.Bytes, x.Bytes);
                Interlocked.Add(ref stat.Count, x.Count);
            }
            if (_smallCount == 0) return;
            node.Children.Add(new DirNode
            {
                Name = _smallCount == 1 ? "‹1 smaller file›" : $"‹{_smallCount} smaller files›",
                FullPath = node.FullPath, Kind = NodeKind.SmallFiles, Parent = node,
                Size = _smallBytes, FileCount = _smallCount, LastWriteUtc = _smallNewest,
            });
        }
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
