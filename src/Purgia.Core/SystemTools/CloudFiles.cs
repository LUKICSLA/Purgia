using System.IO.Enumeration;
using System.Security.Principal;
using Microsoft.Win32;
using Purgia.Core.Util;

namespace Purgia.Core.SystemTools;

/// <summary>A cloud sync folder (OneDrive, Dropbox, iCloud... - anything that uses the Windows cloud files API)</summary>
public sealed record CloudRoot(string Path, string Provider);

/// <summary>A file that is stored on this PC and in the cloud</summary>
public readonly record struct CloudFile(string Path, long Size, DateTime Modified, bool Pinned);

/// <summary>Locally stored cloud files below one top-level folder of a sync root</summary>
public sealed class CloudFolder
{
    public required CloudRoot Root { get; init; }
    /// <summary>Top-level folder name, or "" for the files directly in the root</summary>
    public required string Name { get; init; }
    public List<CloudFile> Files { get; } = new();
    public long Size => Files.Sum(f => f.Size);
    public long PinnedSize => Files.Where(f => f.Pinned).Sum(f => f.Size);
}

/// <summary>
/// "Free up space" for cloud files: files that are downloaded to this PC are switched to online-only. The cloud app then
/// removes the local copy; the file stays in the cloud and in Explorer and downloads again when it is opened. Nothing is
/// deleted. Same as Explorer's "Free up space" (attrib +U -P)
/// </summary>
public static class CloudFiles
{
    private const FileAttributes Pinned = (FileAttributes)0x00080000;            // "Always keep on this device"
    private const FileAttributes Unpinned = (FileAttributes)0x00100000;          // "Free up space"
    private const FileAttributes RecallOnOpen = (FileAttributes)0x00040000;
    private const FileAttributes RecallOnDataAccess = (FileAttributes)0x00400000; // online-only placeholder

    /// <summary>Sync roots of the current user (Windows sync root registry, plus the OneDrive variables as a fallback)</summary>
    public static List<CloudRoot> Roots()
    {
        var list = new List<CloudRoot>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Add(string? path, string provider)
        {
            if (string.IsNullOrWhiteSpace(path)) return;
            try
            {
                var full = System.IO.Path.TrimEndingDirectorySeparator(System.IO.Path.GetFullPath(path));
                if (Directory.Exists(full) && seen.Add(full)) list.Add(new CloudRoot(full, provider));
            }
            catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException) { }
        }

        if (OperatingSystem.IsWindows())
        {
            try
            {
                using var id = WindowsIdentity.GetCurrent();
                var sid = id.User?.Value;
                using var mgr = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\SyncRootManager");
                foreach (var name in mgr?.GetSubKeyNames() ?? Array.Empty<string>())
                {
                    using var roots = mgr!.OpenSubKey(name + @"\UserSyncRoots");
                    if (roots is null || sid is null) continue;
                    // key names look like "OneDrive!S-1-5-21-...!Personal|..." or "Dropbox!S-1-5-21-...!..."
                    var provider = name.Split('!')[0];
                    Add(roots.GetValue(sid) as string, provider);
                }
            }
            catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException) { }
        }
        Add(Environment.GetEnvironmentVariable("OneDriveConsumer"), "OneDrive");
        Add(Environment.GetEnvironmentVariable("OneDriveCommercial"), "OneDrive");
        Add(Environment.GetEnvironmentVariable("OneDrive"), "OneDrive");
        return list;
    }

    /// <summary>
    /// Downloaded cloud files of a sync root, grouped by top-level folder. Reads only attributes - nothing is downloaded.
    /// <paramref name="minAgeDays"/> keeps recently changed files out; pinned files ("Always keep on this device") are included but marked
    /// </summary>
    public static List<CloudFolder> Scan(CloudRoot root, int minAgeDays, Action<string>? progress, CancellationToken ct)
    {
        var folders = new Dictionary<string, CloudFolder>(StringComparer.OrdinalIgnoreCase);
        var limit = DateTime.UtcNow.AddDays(-minAgeDays);
        var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.System };
        var files = new FileSystemEnumerable<CloudFile>(root.Path,
            (ref FileSystemEntry e) => new CloudFile(e.ToFullPath(), e.Length, e.LastWriteTimeUtc.UtcDateTime, (e.Attributes & Pinned) != 0),
            options)
        {
            ShouldIncludePredicate = (ref FileSystemEntry e) =>
                !e.IsDirectory
                && (e.Attributes & FileAttributes.ReparsePoint) != 0                                         // a cloud placeholder...
                && (e.Attributes & (RecallOnDataAccess | RecallOnOpen | FileAttributes.Offline)) == 0          // ...that is downloaded
                && e.LastWriteTimeUtc.UtcDateTime <= limit,
        };

        int n = 0;
        foreach (var f in files)
        {
            ct.ThrowIfCancellationRequested();
            var rel = System.IO.Path.GetRelativePath(root.Path, f.Path);
            int sep = rel.IndexOf(System.IO.Path.DirectorySeparatorChar);
            var top = sep < 0 ? "" : rel[..sep];
            if (!folders.TryGetValue(top, out var folder))
                folders[top] = folder = new CloudFolder { Root = root, Name = top };
            folder.Files.Add(f);
            if (++n % 500 == 0) progress?.Invoke(f.Path);
        }
        return folders.Values.OrderByDescending(f => f.Size).ToList();
    }

    /// <summary>Marks the files online-only; the cloud app removes the local copies in the background</summary>
    public static (int Done, long Bytes, List<string> Errors) FreeUpSpace(IEnumerable<CloudFile> files, bool includePinned, CancellationToken ct)
    {
        int done = 0;
        long bytes = 0;
        var errors = new List<string>();
        Log.Write("=== Cloud files: free up space");
        foreach (var f in files)
        {
            if (ct.IsCancellationRequested) break;
            if (f.Pinned && !includePinned) continue;
            try
            {
                var a = File.GetAttributes(f.Path);
                // only still-downloaded cloud placeholders: a file that was replaced meanwhile by a normal file is left alone
                if ((a & FileAttributes.ReparsePoint) == 0 || (a & RecallOnDataAccess) != 0) continue;
                File.SetAttributes(f.Path, (a & ~Pinned) | Unpinned);
                done++;
                bytes += f.Size;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
            {
                errors.Add($"{f.Path}: {ex.Message}");
            }
        }
        Log.Write($"Cloud files: {done} files ({ByteSize.Format(bytes)}) set to online-only, {errors.Count} errors");
        ActivityStore.Count(ActivityCounter.BytesToCloud, bytes);
        Log.Flush();
        return (done, bytes, errors);
    }
}
