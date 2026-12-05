using System.Buffers.Binary;
using System.Text;

namespace Purgia.Core.Recovery;

/// <summary>Entry of a Recycle Bin $I file: where the file lived and when it was deleted</summary>
public sealed record RecycleInfo(string OriginalPath, long Size, DateTime DeletedUtc);

/// <summary>After the Recycle Bin is emptied, files are left as $Rxxxxxx; the matching $Ixxxxxx files (small, usually intact) tell their real names and folders</summary>
public static class RecycleBinNames
{
    /// <summary>Parses a $I file (Vista - 8: version 1, Windows 10+: version 2)</summary>
    public static RecycleInfo? Parse(ReadOnlySpan<byte> d)
    {
        if (d.Length < 28) return null;
        long version = BinaryPrimitives.ReadInt64LittleEndian(d);
        long size = BinaryPrimitives.ReadInt64LittleEndian(d[8..]);
        long ft = BinaryPrimitives.ReadInt64LittleEndian(d[16..]);
        string path;
        if (version == 1)
        {
            if (d.Length < 24 + 520) return null;
            path = Encoding.Unicode.GetString(d.Slice(24, 520));
        }
        else if (version == 2)
        {
            int chars = BinaryPrimitives.ReadInt32LittleEndian(d[24..]);
            if (chars is < 4 or > 32767 || 28 + chars * 2 > d.Length) return null;
            path = Encoding.Unicode.GetString(d.Slice(28, chars * 2));
        }
        else return null;
        int nul = path.IndexOf('\0');
        if (nul >= 0) path = path[..nul];
        // a real Windows path: "C:\..." or "\\server\share\..."
        if (path.Length < 4 || !(path[1] == ':' && path[2] == '\\' || path.StartsWith(@"\\"))) return null;
        DateTime deleted = ft > 0 && ft < DateTime.MaxValue.ToFileTimeUtc() ? DateTime.FromFileTimeUtc(ft) : DateTime.MinValue;
        return new RecycleInfo(path, size, deleted);
    }

    private static bool InBin(string folder) =>
        folder.Contains("$Recycle.Bin", StringComparison.OrdinalIgnoreCase) || folder.Contains("RECYCLER", StringComparison.OrdinalIgnoreCase);

    /// <summary>Renames $R files and the content of recycled folders to their original names and folders; returns how many were renamed</summary>
    public static int Apply(List<DeletedFile> files, Func<DeletedFile, byte[]> read)
    {
        var index = new Dictionary<string, RecycleInfo>(StringComparer.OrdinalIgnoreCase);
        var parsedI = new List<DeletedFile>();
        foreach (var f in files)
        {
            if (f.Name.Length < 3 || !f.Name.StartsWith("$I", StringComparison.OrdinalIgnoreCase) || f.Size is < 28 or > 70000 || !InBin(f.Folder)) continue;
            byte[] data;
            try { data = read(f); } catch { continue; }
            if (Parse(data) is not { } info) continue;
            index[Key(f.Folder, f.Name[2..])] = info;
            parsedI.Add(f);
        }
        if (index.Count == 0) return 0;

        int renamed = 0;
        foreach (var f in files)
        {
            if (!InBin(f.Folder) && !f.Name.StartsWith("$R", StringComparison.OrdinalIgnoreCase)) continue;
            // the file itself: <bin>\$Rabc123.ext
            if (f.Name.StartsWith("$R", StringComparison.OrdinalIgnoreCase) && index.TryGetValue(Key(f.Folder, f.Name[2..]), out var info))
            {
                var (dir, name) = Split(info.OriginalPath);
                f.Name = name;
                f.Folder = dir;
                f.Note = Note(info, f.Note);
                renamed++;
                continue;
            }
            // inside a recycled folder: <bin>\$Rabc123\sub\file
            var parts = f.Folder.TrimEnd('\\').Split('\\');
            for (int i = parts.Length - 1; i >= 1; i--)
            {
                if (!parts[i].StartsWith("$R", StringComparison.OrdinalIgnoreCase)) continue;
                var binFolder = string.Join('\\', parts.Take(i));
                if (!index.TryGetValue(Key(binFolder, parts[i][2..]), out var folderInfo)) continue;
                var rest = string.Join('\\', parts.Skip(i + 1));
                var (dir, name) = Split(folderInfo.OriginalPath);
                f.Folder = dir.TrimEnd('\\') + "\\" + name + (rest.Length > 0 ? "\\" + rest : "");
                f.Note = Note(folderInfo, f.Note);
                renamed++;
                break;
            }
        }
        // the $I index files themselves are no use once their names are applied
        files.RemoveAll(parsedI.Contains);
        return renamed;
    }

    private static string Key(string folder, string suffix) => folder.TrimEnd('\\') + "|" + suffix;

    /// <summary>"C:\Users\me\a.docx" -> ("\Users\me", "a.docx"); the drive letter is dropped like in scanned paths</summary>
    private static (string Dir, string Name) Split(string path)
    {
        int slash = path.LastIndexOf('\\');
        var dir = slash > 0 ? path[..slash] : "";
        if (dir.Length >= 2 && dir[1] == ':') dir = dir[2..];
        return (dir, path[(slash + 1)..]);
    }

    private static string Note(RecycleInfo info, string? previous)
    {
        var text = "Deleted from the Recycle Bin" + (info.DeletedUtc > DateTime.MinValue ? $" (moved there {info.DeletedUtc.ToLocalTime():d MMM yyyy HH:mm})" : "") + " - original name restored";
        return previous is null ? text : previous + " · " + text;
    }
}
