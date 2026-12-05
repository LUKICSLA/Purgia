using System.IO.Compression;
using System.Text.Json;

namespace Purgia.Core.Recovery;

/// <summary>Saved scan results - a long deep scan does not have to be repeated</summary>
public sealed class RecoverySession
{
    public int Version { get; set; } = 1;
    public string Source { get; set; } = "";
    public string FileSystem { get; set; } = "";
    public long TotalSectors { get; set; }
    public int ClusterSize { get; set; }
    public DateTime CreatedUtc { get; set; }
    public List<SessionFile> Files { get; set; } = new();
}

public sealed class SessionFile
{
    public long RecordNumber { get; set; }
    public string Name { get; set; } = "";
    public string Folder { get; set; } = "";
    public long Size { get; set; }
    public DateTime ModifiedUtc { get; set; }
    public bool IsResident { get; set; }
    public bool IsCarved { get; set; }
    public string? Kind { get; set; }
    public string? Note { get; set; }
    public byte[]? ResidentData { get; set; }
    public List<long[]> Runs { get; set; } = new();
    public RecoveryChance Chance { get; set; }
    public double OverwrittenShare { get; set; }
    public IntegrityState Integrity { get; set; }
}

public static class RecoverySessions
{
    public const string Extension = ".purgia-scan";

    public static void Save(string path, RecoveryVolume volume, IEnumerable<DeletedFile> files)
    {
        var session = new RecoverySession
        {
            Source = volume.Source, FileSystem = volume.FileSystem, TotalSectors = volume.TotalSectors, ClusterSize = volume.ClusterSize,
            CreatedUtc = DateTime.UtcNow,
            Files = files.Select(f => new SessionFile
            {
                RecordNumber = f.RecordNumber, Name = f.Name, Folder = f.Folder, Size = f.Size, ModifiedUtc = f.ModifiedUtc,
                IsResident = f.IsResident, IsCarved = f.IsCarved, Kind = f.Kind, Note = f.Note, ResidentData = f.ResidentData,
                Runs = f.Runs.Select(r => new[] { r.Lcn, r.Length }).ToList(),
                Chance = f.Chance, OverwrittenShare = f.OverwrittenShare, Integrity = f.Integrity,
            }).ToList(),
        };
        using var fs = new FileStream(path, FileMode.Create, FileAccess.Write);
        using var gz = new GZipStream(fs, CompressionLevel.Optimal);
        JsonSerializer.Serialize(gz, session);
    }

    public static (RecoverySession Session, List<DeletedFile> Files) Load(string path)
    {
        using var fs = File.OpenRead(path);
        using var gz = new GZipStream(fs, CompressionMode.Decompress);
        var s = JsonSerializer.Deserialize<RecoverySession>(gz) ?? throw new InvalidDataException("The file is not a Purgia scan.");
        if (s.Version != 1 || s.Source.Length == 0) throw new InvalidDataException("The file is not a Purgia scan or comes from a newer version.");
        var files = s.Files.Select(f => new DeletedFile
        {
            RecordNumber = f.RecordNumber, Name = f.Name, Folder = f.Folder, Size = f.Size, ModifiedUtc = f.ModifiedUtc,
            IsResident = f.IsResident, IsCarved = f.IsCarved, Kind = f.Kind, Note = f.Note, ResidentData = f.ResidentData,
            Runs = f.Runs.Where(r => r.Length == 2).Select(r => (r[0], r[1])).ToList(),
            Chance = f.Chance, OverwrittenShare = f.OverwrittenShare, Integrity = f.Integrity,
        }).ToList();
        return (s, files);
    }

    /// <summary>Null when the volume is the one that was scanned, otherwise why not</summary>
    public static string? Mismatch(RecoveryVolume volume, RecoverySession s) =>
        volume.FileSystem != s.FileSystem || volume.TotalSectors != s.TotalSectors || volume.ClusterSize != s.ClusterSize
            ? $"The source now has {volume.FileSystem} with {volume.TotalSectors:N0} sectors, the scan was made on {s.FileSystem} with {s.TotalSectors:N0} sectors - it is not the same drive or it was formatted."
            : null;
}
