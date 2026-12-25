using System.Text.Json;
using Purgia.Core.Util;

namespace Purgia.Core.Recovery.Mbr;

/// <summary>The first sector of a disk saved in a file, with what tells the disk from another one</summary>
public sealed record MbrBackup(string Model, string Serial, long DiskSize, int SectorSize, DateTime CreatedUtc, byte[] Sector, string Sha256)
{
    public const string Extension = ".mbr";
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    /// <summary>Copies made before every change of a disk</summary>
    public static string Folder => Path.Combine(AppFolders.Data, "mbr-backups");

    public static MbrBackup Of(IMbrDisk disk, byte[] sector) =>
        new(disk.Model, disk.Serial, disk.Length, disk.SectorSize, DateTime.UtcNow, sector, MbrSector.Checksum(sector));

    public static string FileName(int diskNumber) => $"mbr-disk{diskNumber}-{DateTime.Now:yyyy-MM-dd-HHmmss}{Extension}";

    /// <summary>Saves the file, reads it back and compares its checksum with the sector that is on the disk at that moment</summary>
    /// <returns>The checksum both have</returns>
    public string SaveChecked(string path, IMbrDisk disk)
    {
        Save(path);
        var original = disk.Read(0, MbrSector.Size);
        if (original.Length < MbrSector.Size) throw new IOException("The MBR on the disk could not be read again, so the backup could not be checked.");
        string saved = MbrSector.Checksum(Load(path).Sector);
        if (saved != MbrSector.Checksum(original)) throw new IOException("The checksum of the backup is not the same as the checksum of the MBR on the disk. Don't rely on this backup, check the disk and make a new one.");
        return saved;
    }

    public void Save(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        using (var f = new FileStream(path, FileMode.Create, FileAccess.Write))
        {
            JsonSerializer.Serialize(f, this, Json);
            f.Flush(true);
        }
        if (!Load(path).Sector.AsSpan().SequenceEqual(Sector)) throw new IOException("The backup could not be read back.");
    }

    public static MbrBackup Load(string path)
    {
        MbrBackup? b = null;
        try
        {
            if (new FileInfo(path).Length < 64 * 1024) b = JsonSerializer.Deserialize<MbrBackup>(File.ReadAllBytes(path));
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException) { }
        if (b?.Sector is not { Length: MbrSector.Size } || MbrSector.Checksum(b.Sector) != b.Sha256)
            throw new InvalidDataException("This is not a backup of an MBR made by Purgia, or the file is damaged.");
        // the text comes from a file and is shown in a question
        return b with { Model = Plain(b.Model), Serial = Plain(b.Serial) };
    }

    private static string Plain(string? text)
    {
        var s = new string((text ?? "").Where(c => !char.IsControl(c) && char.GetUnicodeCategory(c) != System.Globalization.UnicodeCategory.Format).ToArray());
        return s.Length > 80 ? s[..80] : s;
    }

    /// <summary>Checks that the backup belongs to this disk and can be put back</summary>
    public MbrPlan Restore(IMbrDisk disk, MbrCheck now)
    {
        if (DiskSize != disk.Length || SectorSize != disk.SectorSize)
            throw new InvalidOperationException($"The backup is from another disk ({Model}, {ByteSize.Format(DiskSize)}).");
        if (now.State == MbrState.Unreadable) throw new InvalidOperationException(now.Title + ". " + now.Advice);
        if (now.State == MbrState.NoTable) throw new InvalidOperationException("The whole disk is one drive without a partition table. The backup would overwrite its start.");
        if (now.Sector.AsSpan().SequenceEqual(Sector)) throw new InvalidOperationException("The MBR on the disk is the same as in the backup.");
        var entries = MbrSector.Entries(Sector);
        bool gpt = entries.Any(e => e.Type == MbrEntry.Protective);
        if (!gpt && now.IsGpt) throw new InvalidOperationException("The disk uses GPT now, the backup is from the time when it used MBR. It would hide the partitions of today.");
        if (gpt && !now.IsGpt) throw new InvalidOperationException("The backup is from the time when the disk used GPT. Now it does not, so the backup would hide its partitions.");

        var notes = new List<string>();
        if (Serial != Plain(disk.Serial) || Model != Plain(disk.Model))
            notes.Add($"The size fits, but the name or serial number does not: the backup is from \"{Model}\". This is normal when the disk is connected another way, for example in a USB box. Otherwise it is another disk. A backup also holds the code that runs when a PC starts from the disk, so use only your own files.");
        if (!MbrSector.HasMark(Sector) || !gpt && !MbrSector.IsSane(entries, disk.Length / disk.SectorSize))
            notes.Add("The backup was made when the MBR was empty or damaged. After restoring it, the disk will look empty or damaged again.");
        var gone = MbrSector.Entries(now.Sector).Count(e => !e.IsEmpty && !entries.Any(n => n.Start == e.Start && n.Count == e.Count));
        if (gone > 0 && MbrSector.HasMark(now.Sector))
            notes.Add($"{gone} {(gone == 1 ? "partition" : "partitions")} of the present table will not be there any more.");
        return new MbrPlan(now.Sector, Sector, notes);
    }
}
