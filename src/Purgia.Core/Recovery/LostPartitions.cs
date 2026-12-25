using System.ComponentModel;
using Purgia.Core.Util;

namespace Purgia.Core.Recovery;

/// <summary>Looks for partitions on every physical disk, or inside one disk image</summary>
public sealed class LostPartitions
{
    private double _searched, _total;

    /// <summary>Which disk is read and how far</summary>
    public string Status { get; private set; } = "";
    public double? Share => _total > 0 ? Math.Min(1, _searched / _total) : null;

    public List<(FoundPartition Partition, string Disk)> Found { get; } = new();
    /// <summary>Not in the partition table</summary>
    public IEnumerable<(FoundPartition Partition, string Disk)> Lost => Found.Where(f => !f.Partition.InTable);

    /// <summary>The image a source stands for; null = a drive or a disk, so the physical disks are searched</summary>
    public static string? ImageOf(string source)
    {
        var (path, _) = RecoveryVolume.ParseSource(source);
        return RecoverySource.IsImage(path) && File.Exists(path) ? path : null;
    }

    /// <param name="image">Disk image, null = the disks of this PC</param>
    public async Task SearchAsync(string? image, CancellationToken ct)
    {
        var disks = image is not null
            ? [(image, Path.GetFileName(image), new FileInfo(image).Length)]
            : (await PartitionFinder.ListDisksAsync(ct)).Select(d => (d.Path, $"Disk {d.Number} ({d.Name})", d.Size)).ToList();
        await Task.Run(() => Search(disks, ct), ct);
    }

    private void Search(List<(string Path, string Name, long Size)> disks, CancellationToken ct)
    {
        _total = disks.Sum(d => (double)d.Size);
        double before = 0;
        foreach (var (path, name, size) in disks)
        {
            ct.ThrowIfCancellationRequested();
            var progress = new SyncProgress<double>(p =>
            {
                Status = $"{name} · {p:P0}";
                _searched = before + p * size;
            });
            try { Found.AddRange(PartitionFinder.Scan(path, progress, ct).Select(p => (p, name))); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Win32Exception) { LiveLog.Warn($"{name}: {ex.Message}"); }
            _searched = before += size;
        }
    }

    public static string Describe(FoundPartition p, string disk) =>
        $"Lost {p.FileSystem} partition · {disk} · at {ByteSize.Format(p.Offset)} · {ByteSize.Format(p.Size)}";
}

/// <summary>What the user searches: a drive "C:", a disk "\\.\PhysicalDrive1@offset" or the path of an image</summary>
public static class RecoverySource
{
    public static bool IsDrive(string source) => source.Length == 2 && source[1] == ':';

    public static bool IsImage(string source) => !NeedsAdmin(source);

    /// <summary>Drives and disks are read directly</summary>
    public static bool NeedsAdmin(string source) => IsDrive(source) || source.StartsWith(@"\\.\", StringComparison.Ordinal);
}
