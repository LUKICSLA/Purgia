using System.Collections.Concurrent;
using System.IO.Enumeration;

namespace Purgia.Core.IO;

/// <summary>Test of one entry before its path is created</summary>
public delegate bool EntryTest(ReadOnlySpan<char> name, bool isDirectory, bool isLink);

/// <summary>Reads folders one by one for searches that need to see them whole – from the file table of the drive when it is worth it,
/// otherwise from the folders themselves. Both ways give the same entries; safe for more threads</summary>
public sealed class FolderReader
{
    private readonly MftIndex? _index;
    /// <summary>Records of folders that were returned and will probably be asked about next</summary>
    private readonly ConcurrentDictionary<string, int> _records = new(StringComparer.Ordinal);

    private FolderReader(MftIndex? index) => _index = index;

    /// <summary>The entries come from the table, which is a moment old – check a hit before it is offered</summary>
    public bool FromTable => _index is not null;

    /// <param name="always">Many folders are going to be read, the table pays off also for a small root</param>
    public static FolderReader Open(string root, Action<string>? status, CancellationToken ct, bool always = false)
    {
        var index = MftIndex.TryOpen(root, out int folder, (done, all) => status?.Invoke(MftIndex.Status(done, all)), ct, always);
        return index is null ? new FolderReader(null) : Over(index, root, folder);
    }

    /// <summary>Over a ready index (tests)</summary>
    public static FolderReader Over(MftIndex index, string root, int folder)
    {
        var r = new FolderReader(index);
        r._records[root] = folder;
        return r;
    }

    /// <summary>Entries of a folder that pass the test; everything is asked about, also links</summary>
    public List<FsEntry> Read(string folder, EntryTest test)
    {
        if (_index is not { } index)
        {
            bool Include(ref FileSystemEntry e) => test(e.FileName, e.IsDirectory, SafeWalker.IsReparsePoint(e.Attributes));
            return SafeWalker.ReadDirectory(folder, Include);
        }
        var list = new List<FsEntry>();
        if (!_records.TryRemove(folder, out int record))
        {
            if (index.FindFolder(folder) is not { } found) return list;
            record = found;
        }
        foreach (var n in index.Children(record))
        {
            bool isDirectory = index.IsDirectory(n);
            var name = index.Name(n);
            if (!test(name, isDirectory, index.IsLink(n))) continue;
            if (index.Entry(n, Path.Join(folder, name)) is not { } e) continue;
            if (isDirectory) _records[e.Path] = index.Record(n);
            list.Add(e);
        }
        return list;
    }

    /// <summary>Same as <see cref="SafeWalker.MeasureTree"/></summary>
    public (long Bytes, long Files, DateTime NewestUtc) Measure(string folder, CancellationToken ct) =>
        _index is { } index && index.FindFolder(folder) is { } record ? index.Measure(record, folder, ct) : SafeWalker.MeasureTree(folder, ct);
}
