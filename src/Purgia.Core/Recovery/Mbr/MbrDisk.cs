using Microsoft.Win32.SafeHandles;
using Purgia.Core.DiskTest;
using Purgia.Core.IO;
using Purgia.Core.Util;

namespace Purgia.Core.Recovery.Mbr;

/// <summary>What the MBR code needs from a disk or a disk image</summary>
public interface IMbrDisk
{
    string Model { get; }
    string Serial { get; }
    long Length { get; }
    int SectorSize { get; }
    /// <summary>Whole sectors; empty when they cannot be read</summary>
    byte[] Read(long offset, int count);
}

/// <summary>Disk or image opened for reading</summary>
public sealed class MbrDisk : IMbrDisk, IDisposable
{
    private readonly SafeFileHandle _handle;

    private MbrDisk(SafeFileHandle handle, string model, string serial, long length, int sectorSize)
    {
        _handle = handle;
        (Model, Serial, Length, SectorSize) = (model, serial, length, sectorSize);
    }

    public string Model { get; }
    public string Serial { get; }
    public long Length { get; }
    public int SectorSize { get; }

    public static MbrDisk Open(DiskInfo d) => new(File.OpenHandle(d.Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite), d.Model, d.Serial, d.Size, d.LogicalSectorSize);

    public static MbrDisk OpenImage(string path, int sectorSize = 512) =>
        new(File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite), Path.GetFileName(path), "", new FileInfo(path).Length, sectorSize);

    public byte[] Read(long offset, int count) => Read(_handle, offset, count, SectorSize, Length);

    internal static byte[] Read(SafeFileHandle h, long offset, int count, int sector, long length)
    {
        if (offset < 0 || offset % sector != 0 || count <= 0) return [];
        // a disk with 4 KB sectors gives only whole ones
        int whole = (count + sector - 1) / sector * sector, got = 0;
        if (offset + whole > length) return [];
        var b = new byte[whole];
        try
        {
            while (got < whole)
            {
                int n = RandomAccess.Read(h, b.AsSpan(got), offset + got);
                if (n <= 0) return [];
                got += n;
            }
        }
        catch (IOException) { return []; }
        return b.AsSpan(0, count).ToArray();
    }

    public void Dispose() => _handle.Dispose();
}

/// <summary>What was done, with SHA-256 checksums that were compared: the old MBR on the disk and in the backup, the new one as planned and as read back</summary>
public sealed record MbrWritten(string Backup, string OldChecksum, string NewChecksum);

/// <summary>Writes the first sector of a physical disk. Every check is made again right before it, and the old sector is saved first</summary>
public static class MbrWriter
{
    /// <summary>Why this disk must not be written to, or null. The disk Windows runs from never is: a mistake there could not be taken back</summary>
    public static async Task<string?> RefusalAsync(DiskInfo disk, CancellationToken ct) => (await LookAsync(disk, ct)).Refusal;

    private static async Task<(string? Refusal, List<string> Letters)> LookAsync(DiskInfo disk, CancellationToken ct)
    {
        var now = (await Wiper.ListDisksAsync(ct)).FirstOrDefault(d => d.Number == disk.Number);
        return (Refusal(disk, now), now?.Letters ?? []);
    }

    /// <param name="now">What Windows says about the disk, null = nothing</param>
    internal static string? Refusal(DiskInfo disk, Wiper.DiskInfo? now)
    {
        if (now is null || now.Size != disk.Size) return "Windows does not say what the disk is used for, so Purgia does not write to it.";
        return Wiper.DiskRefusal(now) is { } why
            ? why + " Purgia never changes the MBR of such a disk. Connect it to another PC, or use the recovery environment of Windows, see Help."
            : null;
    }

    /// <summary>Writes the sector, reads it back and lets Windows look at the disk again</summary>
    public static async Task<MbrWritten> WriteAsync(DiskInfo disk, MbrPlan plan, CancellationToken ct)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        var (why, letters) = await LookAsync(disk, ct);
        if (why is not null) throw new InvalidOperationException(why);
        return await Task.Run(() =>
        {
            if (DiskInventory.ListDisks().FirstOrDefault(d => d.Number == disk.Number) != disk)
                throw new InvalidOperationException($"Disk {disk.Number} is not the disk you chose any more. Nothing was written, choose the disk again.");
            var map = DiskInventory.ReadLayout(disk);
            // two ways of asking have to agree, otherwise the check below would not know about every partition
            if (letters.FirstOrDefault(l => map.Partitions.All(p => p.Letter != l + ":")) is { } unknown)
                throw new InvalidOperationException($"Purgia could not find out where {unknown}: is on the disk. Nothing was written, try it again.");
            // also Linux or a locked BitLocker drive, which Windows itself cannot read
            var volumes = map.Partitions.Where(p => p.WindowsFs is { Length: > 0 } || p.Fs is not null).Select(p => (p.Offset, p.Length, p.Letter ?? p.FileSystemText)).ToList();
            using var h = DiskTestNative.Open(disk.Path, DiskTestNative.GENERIC_READ | DiskTestNative.GENERIC_WRITE, DiskTestNative.FILE_FLAG_WRITE_THROUGH);
            if (h.IsInvalid) throw new IOException($"Disk {disk.Number} could not be opened for writing: {DiskTestNative.LastError().Message}");
            ct.ThrowIfCancellationRequested(); // from here on it is finished
            var backup = RecoveryTarget.FreePath(Path.Combine(MbrBackup.Folder, MbrBackup.FileName(disk.Number)));
            var written = Write(h, new Target(h, disk), plan, volumes, backup);
            DiskTestNative.Query(h, DiskTestNative.IOCTL_DISK_UPDATE_PROPERTIES);
            Log.Write($"MBR of disk {disk.Number} ({disk.Model}) written, SHA-256 {written.NewChecksum}; the old one is in {backup}, SHA-256 {written.OldChecksum}");
            ActivityStore.Count(ActivityCounter.MbrWrites);
            return written;
        }, ct);
    }

    private sealed class Target(SafeFileHandle h, DiskInfo d) : IMbrDisk
    {
        public string Model => d.Model;
        public string Serial => d.Serial;
        public long Length => d.Size;
        public int SectorSize => d.LogicalSectorSize;
        public byte[] Read(long offset, int count) => MbrDisk.Read(h, offset, count, SectorSize, Length);
    }

    /// <param name="volumes">Partitions with a file system; the new table has to keep them</param>
    internal static MbrWritten Write(SafeFileHandle h, IMbrDisk disk, MbrPlan plan, IEnumerable<(long Offset, long Length, string Name)> volumes, string backup)
    {
        var old = disk.Read(0, disk.SectorSize);
        if (old.Length < MbrSector.Size || !old.AsSpan(0, MbrSector.Size).SequenceEqual(plan.Before))
            throw new InvalidOperationException("The disk changed in the meantime. Nothing was written, check it again.");
        if (LostVolume(disk, plan.After, volumes) is { } name)
            throw new InvalidOperationException($"{name} is a working partition of this disk and the new table does not have it, so you would lose access to it. Nothing was written.");

        var before = MbrBackup.Of(disk, plan.Before).SaveChecked(backup, disk); // nothing is written without a good backup
        var sector = old.ToArray(); // a 4 KB sector has more in it than the MBR
        plan.After.CopyTo(sector, 0);
        try { RandomAccess.Write(h, sector, 0); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new IOException($"The MBR could not be written: {ex.Message}\n\nThe previous one is saved in {backup}", ex);
        }
        try { RandomAccess.FlushToDisk(h); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { } // not every USB adapter knows it; what counts is the read below
        var now = disk.Read(0, disk.SectorSize);
        string planned = MbrSector.Checksum(plan.After);
        if (!now.AsSpan().SequenceEqual(sector) || MbrSector.Checksum(now) != planned)
            throw new IOException($"The disk did not keep what was written, it may be failing or write-protected.\n\nThe previous MBR is saved in {backup}");
        return new MbrWritten(backup, before, planned);
    }

    /// <summary>A partition with a file system that the new table would not have in the same place and size</summary>
    internal static string? LostVolume(IMbrDisk disk, byte[] after, IEnumerable<(long Offset, long Length, string Name)> volumes)
    {
        var starts = PartitionFinder.TableOffsets((offset, count) => offset == 0 ? after[..count] : disk.Read(offset, count), disk.SectorSize);
        var primary = MbrSector.Entries(after).Where(e => !e.IsEmpty && !e.IsExtended && e.Type != MbrEntry.Protective)
            .GroupBy(e => (long)e.Start * disk.SectorSize).ToDictionary(g => g.Key, g => g.Min(e => (long)e.Count * disk.SectorSize));
        foreach (var (offset, length, name) in volumes)
            if (!starts.Contains(offset) || primary.TryGetValue(offset, out long size) && size < length) return name;
        return null;
    }
}
