using System.IO.Enumeration;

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

    /// <summary>Direct children; empty on error</summary>
    public static List<FsEntry> ReadDirectory(string directory)
    {
        var list = new List<FsEntry>();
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
                Options);

            foreach (var item in enumerable)
                list.Add(item);
        }
        catch (Exception ex) when (IsIoNoise(ex))
        {
            // inaccessible / missing / just deleted - ignore
        }
        return list;
    }

    /// <summary>Looks at direct children without creating their names and paths; what was seen before an error stays seen</summary>
    public static void VisitDirectory(string directory, FileSystemEnumerable<bool>.FindPredicate visit)
    {
        try
        {
            var enumerable = new FileSystemEnumerable<bool>(directory, (ref FileSystemEntry _) => true, Options) { ShouldIncludePredicate = visit };
            foreach (var _ in enumerable) { }
        }
        catch (Exception ex) when (IsIoNoise(ex))
        {
            // inaccessible / missing / just deleted - ignore
        }
    }

    public static bool IsReparsePoint(FileAttributes a) => (a & FileAttributes.ReparsePoint) != 0;

    /// <summary>Files matching the mask (optionally recursive)</summary>
    /// <param name="excluded">Folders that are not entered at all</param>
    public static IEnumerable<FsEntry> EnumerateFiles(
        string root,
        string pattern = "*",
        bool recursive = true,
        CancellationToken ct = default,
        Action<string>? onDirectory = null,
        PathFilter? excluded = null)
    {
        if (!Directory.Exists(root)) yield break;
        if (excluded?.Contains(root) == true) yield break;
        if (IsReparseDirectory(root)) yield break;

        bool matchAll = pattern is "*" or "*.*";
        var stack = new Stack<string>();
        stack.Push(root);

        while (stack.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            var dir = stack.Pop();
            onDirectory?.Invoke(dir);

            foreach (var entry in ReadDirectory(dir))
            {
                if (IsReparsePoint(entry.Attributes))
                    continue;

                if (entry.IsDirectory)
                {
                    if (recursive && !ScanTuning.IsSkipped(entry.Path) && excluded?.Contains(entry.Path) != true) stack.Push(entry.Path);
                    continue;
                }

                if (matchAll || FileSystemName.MatchesSimpleExpression(pattern, entry.Name, ignoreCase: true))
                    yield return entry;
            }
        }
    }

    /// <summary>All subfolders, recursively (no reparse points)</summary>
    public static IEnumerable<FsEntry> EnumerateDirectories(string root, CancellationToken ct = default)
    {
        if (!Directory.Exists(root)) yield break;
        var stack = new Stack<string>();
        stack.Push(root);
        while (stack.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            var dir = stack.Pop();
            foreach (var entry in ReadDirectory(dir))
            {
                if (!entry.IsDirectory || IsReparsePoint(entry.Attributes)) continue;
                if (ScanTuning.IsSkipped(entry.Path)) continue;
                yield return entry;
                stack.Push(entry.Path);
            }
        }
    }

    /// <summary>Total file size of the tree</summary>
    public static (long Bytes, long Files, DateTime NewestUtc) MeasureTree(string root, CancellationToken ct = default)
    {
        long bytes = 0, files = 0;
        DateTime newest = DateTime.MinValue;
        foreach (var f in EnumerateFiles(root, "*", true, ct))
        {
            bytes += f.Length;
            files++;
            if (f.LastWriteUtc > newest) newest = f.LastWriteUtc;
        }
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
