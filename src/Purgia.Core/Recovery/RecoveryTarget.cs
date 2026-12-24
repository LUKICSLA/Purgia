using Purgia.Core.IO;

namespace Purgia.Core.Recovery;

/// <summary>Where a recovered file is written. Names and folders come from the scanned disk, an image or a saved scan, so they are not trusted</summary>
public static class RecoveryTarget
{
    /// <summary>The path itself, or "name (2).ext" and so on when a file is already there</summary>
    public static string FreePath(string path)
    {
        var stem = Path.Combine(Path.GetDirectoryName(path)!, Path.GetFileNameWithoutExtension(path));
        var free = path;
        for (int i = 2; File.Exists(free); i++) free = $"{stem} ({i}){Path.GetExtension(path)}";
        return free;
    }

    private static readonly HashSet<string> DeviceNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL", "CONIN$", "CONOUT$",
        "COM0", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT0", "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
    };

    private static readonly char[] Invalid = Path.GetInvalidFileNameChars().Union("\\/:*?\"<>|").ToArray();

    /// <summary>One file or folder name that Windows takes literally: no "..", device names or characters with a meaning</summary>
    public static string SafeName(string name)
    {
        foreach (var c in Invalid) name = name.Replace(c, '_');
        name = name.TrimEnd('.', ' '); // Windows drops them, ".." would lead out of the folder
        if (name.Length == 0) return "_";
        return DeviceNames.Contains(name.Split('.')[0].TrimEnd()) ? "_" + name : name;
    }

    /// <summary>Folder for the file inside the chosen one</summary>
    /// <summary>Saving would write to the disk that is being searched</summary>
    /// <param name="source">"D:" or a lost partition "\\.\PhysicalDrive1@1048576"; an image never is</param>
    /// <param name="target">Real path of the chosen folder, links followed</param>
    /// <param name="targetDisks">Numbers of the disks the target lies on; null = Windows does not say it</param>
    public static bool IsOnSource(string source, string target, IReadOnlyList<int>? targetDisks)
    {
        const string disk = @"\\.\PhysicalDrive";
        var path = RecoveryVolume.ParseSource(source).Path;
        if (path.Length == 2 && path[1] == ':') return target.StartsWith(path, StringComparison.OrdinalIgnoreCase);
        if (!path.StartsWith(disk, StringComparison.OrdinalIgnoreCase) || !int.TryParse(path.AsSpan(disk.Length), out int number)) return false;
        if (targetDisks is not null) return targetDisks.Contains(number);
        return !target.StartsWith(@"\\", StringComparison.Ordinal); // rather one warning too many, but not for a network folder
    }

    public static string FolderFor(string target, string originalFolder)
    {
        var folder = originalFolder.Split('\\', StringSplitOptions.RemoveEmptyEntries).Select(SafeName).Aggregate(target, Path.Combine);
        if (!PathSafety.IsSameOrUnder(folder, target)) throw new IOException("the original folder leads out of the chosen one");
        return folder;
    }
}
