using System.IO.Enumeration;

namespace Purgia.Core.IO;

/// <summary>Files from a certain size below a folder: from the file table of the drive when that is possible, otherwise folder by folder.
/// Both ways leave out the same things (links, skipped and excluded folders)</summary>
public static class BigFiles
{
    /// <param name="enter">Extra test of a folder (name, path)</param>
    /// <param name="named">Test of the file name, before its path is created</param>
    /// <param name="scanned">Number of files that were looked at so far</param>
    /// <param name="status">Folder or phase for the progress line</param>
    public static IEnumerable<FsEntry> Find(string root, long minBytes, PathFilter excluded, Action<long> scanned, Action<string> status,
        CancellationToken ct, Func<string, string, bool>? enter = null, NameTest? named = null)
    {
        minBytes = Math.Max(1, minBytes);
        if (!Directory.Exists(root) || excluded.Contains(root) || SafeWalker.IsReparseDirectory(root)) return [];
        bool Enter(string name, string path) => !ScanTuning.IsSkipped(path) && !excluded.Contains(path) && (enter is null || enter(name, path));
        return MftIndex.TryOpen(root, out int folder, (done, all) => { scanned(done); status(MftIndex.Status(done, all)); }, ct) is { } index
            ? FromTable(index, folder, minBytes, Enter, scanned, status, ct, named)
            : Walk(root, minBytes, Enter, scanned, status, ct, named);
    }

    /// <summary>The table is a moment old and nobody may be offered a file that is gone, so every hit is checked</summary>
    public static IEnumerable<FsEntry> FromTable(MftIndex index, int folder, long minBytes, Func<string, string, bool> enter, Action<long> scanned,
        Action<string> status, CancellationToken ct, NameTest? named = null)
    {
        scanned(index.FileCount);
        int n = 0;
        foreach (var f in index.Files(folder, minBytes, enter, ct, named))
        {
            if ((++n & 63) == 0) { ct.ThrowIfCancellationRequested(); status(f.Path); }
            FsEntry now;
            try
            {
                var fi = new FileInfo(f.Path);
                if (!fi.Exists || SafeWalker.IsReparsePoint(fi.Attributes) || fi.Length < minBytes) continue;
                now = f with { Length = fi.Length, LastWriteUtc = fi.LastWriteTimeUtc, Attributes = fi.Attributes };
            }
            catch (Exception ex) when (SafeWalker.IsIoNoise(ex)) { continue; } // no access - a normal walk would not list it either
            yield return now;
        }
    }

    public static IEnumerable<FsEntry> Walk(string root, long minBytes, Func<string, string, bool> enter, Action<long> scanned, Action<string> status, CancellationToken ct,
        NameTest? named = null)
    {
        long files = 0;
        bool FolderOrBig(ref FileSystemEntry e)
        {
            if (SafeWalker.IsReparsePoint(e.Attributes)) return false;
            if (e.IsDirectory) return true;
            files++;
            return e.Length >= minBytes && (named is null || named(e.FileName));
        }
        var stack = new Stack<string>();
        stack.Push(root);
        while (stack.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            var dir = stack.Pop();
            status(dir);
            foreach (var e in SafeWalker.ReadDirectory(dir, FolderOrBig))
            {
                if (!e.IsDirectory) yield return e;
                else if (enter(e.Name, e.Path)) stack.Push(e.Path);
            }
            scanned(files);
        }
    }
}
