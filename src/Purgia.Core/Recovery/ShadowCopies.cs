using System.Text.Json;
using Purgia.Core.IO;
using Purgia.Core.SystemTools;
using Purgia.Core.Util;

namespace Purgia.Core.Recovery;

/// <summary>Windows shadow copy (restore point snapshot of a volume)</summary>
public sealed class ShadowCopy
{
    public required string Id { get; init; }
    /// <summary>\\?\GLOBALROOT\Device\HarddiskVolumeShadowCopyN</summary>
    public required string Device { get; init; }
    public DateTime Created { get; init; }
    /// <summary>"C:" or empty when the volume has no letter</summary>
    public string Drive { get; init; } = "";
}

public enum SnapshotFileState { Deleted, OlderVersion }

/// <summary>File that exists in a snapshot but is gone or different now</summary>
public sealed class SnapshotFile
{
    public required string RelativePath { get; init; }
    public required string SnapshotPath { get; init; }
    /// <summary>Where the file lives (or lived) on the drive</summary>
    public required string OriginalPath { get; init; }
    public long Size { get; init; }
    public DateTime LastWriteUtc { get; init; }
    public SnapshotFileState State { get; init; }
    public DateTime SnapshotCreated { get; init; }
}

/// <summary>Recovery of deleted and overwritten files from shadow copies - works even when the clusters were reused</summary>
public static class ShadowCopies
{
    private const string ListScript = """
        $ErrorActionPreference = 'Stop'
        $vols = @{}
        Get-CimInstance Win32_Volume | ForEach-Object { if ($_.DriveLetter) { $vols[$_.DeviceID] = $_.DriveLetter } }
        $list = Get-CimInstance Win32_ShadowCopy | ForEach-Object {
          [pscustomobject]@{ Id = $_.ID; Device = $_.DeviceObject; Created = $_.InstallDate.ToUniversalTime().ToString('o'); Drive = [string]$vols[$_.VolumeName] }
        }
        ConvertTo-Json -InputObject @($list) -Compress
        """;

    /// <summary>All shadow copies (admin); newest first</summary>
    public static async Task<List<ShadowCopy>> ListAsync(CancellationToken ct)
    {
        if (!OperatingSystem.IsWindows()) return new List<ShadowCopy>();
        var (code, output, err) = await PowerShellRunner.RunAsync(ListScript, ct);
        if (code != 0)
            throw new InvalidOperationException(err.Contains("denied", StringComparison.OrdinalIgnoreCase)
                ? "Purgia must run as administrator to read shadow copies."
                : "Shadow copies could not be listed: " + err.Trim());
        return Parse(output);
    }

    public static List<ShadowCopy> Parse(string json)
    {
        var list = new List<ShadowCopy>();
        json = json.Trim();
        if (json.Length == 0) return list;
        using var doc = JsonDocument.Parse(json);
        var items = doc.RootElement.ValueKind == JsonValueKind.Array ? doc.RootElement.EnumerateArray().ToList() : new List<JsonElement> { doc.RootElement };
        foreach (var e in items)
        {
            string S(string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
            if (S("Device") is not { Length: > 0 } device) continue;
            DateTime.TryParse(S("Created"), null, System.Globalization.DateTimeStyles.RoundtripKind, out var created);
            list.Add(new ShadowCopy { Id = S("Id"), Device = device.TrimEnd('\\'), Created = created.ToUniversalTime(), Drive = S("Drive").TrimEnd('\\') });
        }
        return list.OrderByDescending(s => s.Created).ToList();
    }

    /// <summary>Path of a live folder inside the snapshot</summary>
    public static string MapToSnapshot(ShadowCopy copy, string livePath)
    {
        var full = Path.GetFullPath(livePath);
        var rel = full.Length > 3 ? full[3..] : "";
        return copy.Device + "\\" + rel;
    }

    /// <summary>Compares a snapshot folder with the live folder (testable without Windows)</summary>
    public static IEnumerable<SnapshotFile> Compare(string snapshotFolder, string liveFolder, DateTime snapshotCreated, bool includeOlderVersions,
        CancellationToken ct, Action<string>? onDirectory = null)
    {
        snapshotFolder = snapshotFolder.TrimEnd('\\', '/');
        foreach (var f in SafeWalker.EnumerateFiles(snapshotFolder, "*", true, ct, onDirectory))
        {
            var rel = f.Path.Length > snapshotFolder.Length ? f.Path[(snapshotFolder.Length + 1)..] : f.Name;
            var live = Path.Combine(liveFolder, rel);
            SnapshotFileState state;
            if (!File.Exists(live)) state = SnapshotFileState.Deleted;
            else if (!includeOlderVersions) continue;
            else
            {
                FileInfo fi;
                try { fi = new FileInfo(live); } catch { continue; }
                // same size and time = unchanged
                if (fi.Length == f.Length && Math.Abs((fi.LastWriteTimeUtc - f.LastWriteUtc).TotalSeconds) < 2) continue;
                state = SnapshotFileState.OlderVersion;
            }
            yield return new SnapshotFile
            {
                RelativePath = rel, SnapshotPath = f.Path, OriginalPath = live, Size = f.Length,
                LastWriteUtc = f.LastWriteUtc, State = state, SnapshotCreated = snapshotCreated,
            };
        }
    }

    /// <summary>Searches every snapshot of the folder's drive; each path once, from the newest snapshot that has it</summary>
    public static List<SnapshotFile> Find(IEnumerable<ShadowCopy> copies, string liveFolder, bool includeOlderVersions,
        IProgress<string>? progress, CancellationToken ct)
    {
        var drive = Path.GetPathRoot(Path.GetFullPath(liveFolder))?[..2] ?? "";
        var result = new Dictionary<string, SnapshotFile>(StringComparer.OrdinalIgnoreCase);
        foreach (var copy in copies.Where(c => c.Drive.Equals(drive, StringComparison.OrdinalIgnoreCase)).OrderByDescending(c => c.Created))
        {
            ct.ThrowIfCancellationRequested();
            var snapFolder = MapToSnapshot(copy, liveFolder);
            LiveLog.Section($"Shadow copy from {copy.Created.ToLocalTime():g}");
            foreach (var f in Compare(snapFolder, liveFolder, copy.Created, includeOlderVersions, ct, d => progress?.Report(d)))
                result.TryAdd(f.RelativePath, f);
        }
        LiveLog.Done($"Found {result.Count:N0} files in shadow copies");
        return result.Values.OrderBy(f => f.RelativePath, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>Copies the file out of the snapshot; never overwrites - adds a suffix instead. Returns the target path</summary>
    public static string Restore(SnapshotFile file, string? targetRoot)
    {
        var target = targetRoot is null ? file.OriginalPath : Path.Combine(targetRoot, file.RelativePath);
        if (File.Exists(target))
        {
            var dir = Path.GetDirectoryName(target)!;
            var name = Path.GetFileNameWithoutExtension(target);
            var ext = Path.GetExtension(target);
            var stamp = file.SnapshotCreated.ToLocalTime().ToString("yyyy-MM-dd HHmm");
            target = Path.Combine(dir, $"{name} ({stamp}){ext}");
            for (int i = 2; File.Exists(target); i++) target = Path.Combine(dir, $"{name} ({stamp}) {i}{ext}");
        }
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        File.Copy(file.SnapshotPath, target, overwrite: false);
        try { File.SetLastWriteTimeUtc(target, file.LastWriteUtc); } catch { }
        Log.Write($"SHADOW RESTORE {file.SnapshotPath} -> {target}");
        ActivityStore.Count(ActivityCounter.VersionsRestored);
        return target;
    }
}
