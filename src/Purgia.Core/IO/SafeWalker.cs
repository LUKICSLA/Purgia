using System.IO.Enumeration;
using Purgia.Core.Util;

namespace Purgia.Core.IO;

/// <summary>One file-system entry (file or folder)</summary>
public readonly record struct FsEntry(
    string Path,
    string Name,
    bool IsDirectory,
    long Length,
    DateTime LastWriteUtc,
    FileAttributes Attributes);

/// <summary>Safe traversal: no reparse points, no cloud placeholders, inaccessible folders skipped</summary>
public static class SafeWalker
{
    private static readonly EnumerationOptions Options = new()
    {
        IgnoreInaccessible = true,
        RecurseSubdirectories = false,
        ReturnSpecialDirectories = false,
        AttributesToSkip = 0,
        MatchType = MatchType.Simple,
    };

    /// <summary>Direct children; what was read before an error is kept</summary>
    /// <param name="include">Test on the raw entry, before its name and path are created</param>
    public static List<FsEntry> ReadDirectory(string directory, FileSystemEnumerable<FsEntry>.FindPredicate? include = null)
    {
        var list = new List<FsEntry>();
        int files = 0;
        bool Include(ref FileSystemEntry e)
        {
            if (!e.IsDirectory) files++;
            return include is null || include(ref e);
        }
        try
        {
            var enumerable = new FileSystemEnumerable<FsEntry>(
                directory,
                (ref FileSystemEntry e) => new FsEntry(
                    e.ToFullPath(),
                    e.FileName.ToString(),
                    e.IsDirectory,
                    e.IsDirectory ? 0 : e.Length,
                    e.LastWriteTimeUtc.UtcDateTime,
                    e.Attributes),
                Options) { ShouldIncludePredicate = Include };

            foreach (var item in enumerable)
                list.Add(item);
        }
        catch (Exception ex) when (IsIoNoise(ex))
        {
            // inaccessible / missing / just deleted - ignore
        }
        ActivityStore.Checked(files);
        return list;
    }

    /// <summary>Looks at direct children without creating their names and paths; what was seen before an error stays seen</summary>
    public static void VisitDirectory(string directory, FileSystemEnumerable<bool>.FindPredicate visit)
    {
        int files = 0;
        bool Visit(ref FileSystemEntry e)
        {
            if (!e.IsDirectory) files++;
            return visit(ref e);
        }
        try
        {
            var enumerable = new FileSystemEnumerable<bool>(directory, (ref FileSystemEntry _) => true, Options) { ShouldIncludePredicate = Visit };
            foreach (var _ in enumerable) { }
        }
        catch (Exception ex) when (IsIoNoise(ex))
        {
            // inaccessible / missing / just deleted - ignore
        }
        ActivityStore.Checked(files);
    }

    /// <summary>Since when a file is here: a file unpacked or copied today keeps its old date of change, but is not old</summary>
    public static DateTime Since(DateTime created, DateTime written) => created > written ? created : written;

    public static bool IsReparsePoint(FileAttributes a) => (a & FileAttributes.ReparsePoint) != 0;

    /// <summary>Files matching the mask (optionally recursive)</summary>
    /// <param name="excluded">Folders that are not entered at all</param>
    /// <param name="wanted">Cheap test before the name and path of a file are created; most files of a disk end here</param>
    public static IEnumerable<FsEntry> EnumerateFiles(
        string root,
        string pattern = "*",
        bool recursive = true,
        CancellationToken ct = default,
        Action<string>? onDirectory = null,
        PathFilter? excluded = null,
        FileSystemEnumerable<FsEntry>.FindPredicate? wanted = null)
    {
        if (!Directory.Exists(root)) yield break;
        if (excluded?.Contains(root) == true) yield break;
        if (IsReparseDirectory(root)) yield break;

        bool matchAll = pattern is "*" or "*.*";
        bool Include(ref FileSystemEntry e)
        {
            if (IsReparsePoint(e.Attributes)) return false;
            if (e.IsDirectory) return recursive;
            return (matchAll || FileSystemName.MatchesSimpleExpression(pattern, e.FileName, ignoreCase: true))
                   && (wanted is null || wanted(ref e));
        }

        var stack = new Stack<string>();
        stack.Push(root);

        while (stack.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            var dir = stack.Pop();
            onDirectory?.Invoke(dir);

            foreach (var entry in ReadDirectory(dir, Include))
            {
                if (!entry.IsDirectory) yield return entry;
                else if (!ScanTuning.IsSkipped(entry.Path) && excluded?.Contains(entry.Path) != true) stack.Push(entry.Path);
            }
        }
    }

    /// <summary>All subfolders, recursively (no reparse points)</summary>
    /// <param name="excluded">Folders that are left out with everything inside</param>
    public static IEnumerable<FsEntry> EnumerateDirectories(string root, CancellationToken ct = default, PathFilter? excluded = null)
    {
        if (!Directory.Exists(root)) yield break;
        static bool Include(ref FileSystemEntry e) => e.IsDirectory && !IsReparsePoint(e.Attributes);
        var stack = new Stack<string>();
        stack.Push(root);
        while (stack.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            var dir = stack.Pop();
            foreach (var entry in ReadDirectory(dir, Include))
            {
                if (ScanTuning.IsSkipped(entry.Path) || excluded?.Contains(entry.Path) == true) continue;
                yield return entry;
                stack.Push(entry.Path);
            }
        }
    }

    /// <summary>Everything in a folder that is going to be deleted: files and links, also in cloud folders (OneDrive...), which the other walks skip.
    /// Links are returned, never entered</summary>
    /// <param name="folders">Receives the folder itself and all its real subfolders</param>
    public static IEnumerable<(FsEntry Entry, ReparseKind Kind)> EnumerateForDeletion(string root, List<string> folders, CancellationToken ct = default)
    {
        if (!Directory.Exists(root) || Reparse.IsLinkedDirectory(root)) yield break;
        var stack = new Stack<string>();
        stack.Push(root);
        while (stack.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            var dir = stack.Pop();
            folders.Add(dir);
            foreach (var e in ReadDirectory(dir))
            {
                var kind = Reparse.KindOf(e.Path, e.Attributes);
                if (!e.IsDirectory || kind is ReparseKind.Link or ReparseKind.Other) yield return (e, kind);
                else if (!ScanTuning.IsSkipped(e.Path)) stack.Push(e.Path);
            }
        }
    }

    /// <summary>Total file size of the tree; only folder paths are created</summary>
    public static (long Bytes, long Files, DateTime NewestUtc) MeasureTree(string root, CancellationToken ct = default) =>
        Measure(root, "*", true, null, ct);

    /// <summary>Same files as <see cref="EnumerateFiles"/>, but only their totals</summary>
    /// <param name="notNewerThanUtc">Newer files are not counted</param>
    public static (long Bytes, long Files, DateTime NewestUtc) Measure(string root, string pattern, bool recursive, DateTime? notNewerThanUtc,
        CancellationToken ct = default, Action<string>? onDirectory = null, PathFilter? excluded = null)
    {
        long bytes = 0, files = 0;
        DateTime newest = DateTime.MinValue;
        bool Count(ref FileSystemEntry e)
        {
            var written = e.LastWriteTimeUtc.UtcDateTime;
            if (Since(e.CreationTimeUtc.UtcDateTime, written) > notNewerThanUtc) return false;
            bytes += e.Length;
            files++;
            if (written > newest) newest = written;
            return false; // counted - nothing to return
        }
        foreach (var _ in EnumerateFiles(root, pattern, recursive, ct, onDirectory, excluded, Count)) { }
        return (bytes, files, newest);
    }

    public static bool IsReparseDirectory(string path)
    {
        try
        {
            var attr = File.GetAttributes(path);
            return IsReparsePoint(attr);
        }
        catch (Exception ex) when (IsIoNoise(ex))
        {
            return false;
        }
    }

    public static bool IsIoNoise(Exception ex) =>
        ex is IOException or UnauthorizedAccessException or System.Security.SecurityException or ArgumentException;
}
