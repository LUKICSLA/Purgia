using System.Buffers.Binary;
using Purgia.Core.DiskTest;
using Purgia.Core.Util;

namespace Purgia.Core.Recovery.Mbr;

public enum MbrState
{
    /// <summary>A partition table that makes sense</summary>
    Healthy,
    /// <summary>GPT disk with a good protective MBR</summary>
    HealthyGpt,
    /// <summary>The first sector cannot be read</summary>
    Unreadable,
    /// <summary>The partitions are fine, only the 55 AA at the end is gone</summary>
    MarkMissing,
    /// <summary>GPT is fine, its protective MBR is not</summary>
    ProtectiveMissing,
    /// <summary>A valid table without partitions, or nothing at all</summary>
    Empty,
    /// <summary>Entries that cannot be true</summary>
    Damaged,
    /// <summary>The main GPT is damaged; the MBR is not the problem</summary>
    GptDamaged,
    /// <summary>Partitions in the MBR and a GPT that does not belong to them</summary>
    Mixed,
    /// <summary>A file system from the first sector on, there is no partition table at all</summary>
    NoTable,
    /// <summary>Dynamic disk of Windows: the real partitions are in a database at its end</summary>
    Dynamic,
}

/// <summary>What the first sector of a disk looks like and what can be done about it</summary>
public sealed record MbrCheck(MbrState State, byte[] Sector, string Title, string Advice)
{
    /// <summary>Can be repaired without searching the disk</summary>
    public bool CanFix => State is MbrState.MarkMissing or MbrState.ProtectiveMissing;
    /// <summary>Partitions found on the disk can be written to the table</summary>
    public bool CanRebuild => State is MbrState.Healthy or MbrState.Empty or MbrState.Damaged;
    public bool IsGpt => State is MbrState.HealthyGpt or MbrState.ProtectiveMissing or MbrState.GptDamaged
        || State == MbrState.MarkMissing && MbrSector.Entries(Sector).Any(e => e.Type == MbrEntry.Protective);
    public bool IsProblem => State is not (MbrState.Healthy or MbrState.HealthyGpt or MbrState.NoTable or MbrState.Dynamic);

    public static MbrCheck Of(IMbrDisk disk)
    {
        var b = disk.Read(0, MbrSector.Size);
        if (b.Length < MbrSector.Size)
            return new(MbrState.Unreadable, [], "The first sector cannot be read",
                "The disk may be failing. Don't write to it. Save a drive image in File recovery first and look for your files there.");

        MbrCheck Is(MbrState state, string title, string advice) => new(state, b, title, advice);

        long sectors = disk.Length / disk.SectorSize;
        var entries = MbrSector.Entries(b);
        bool mark = MbrSector.HasMark(b), protective = entries.Any(e => e.Type == MbrEntry.Protective);
        bool main = HasGpt(disk, 1), backup = HasGpt(disk, sectors - 1);
        string? wholeDisk = PartitionFinder.ParseBoot(b)?.FileSystem; // it starts where the table would be
        bool sane = !protective && wholeDisk is null && MbrSector.IsSane(entries, sectors);

        if (sane && entries.Any(e => e.Type == MbrEntry.Dynamic))
            return Is(MbrState.Dynamic, "Dynamic disk", "Windows keeps the partitions of this disk in its own database. Purgia can back up its MBR, but not repair it.");
        if (sane && main)
            return Is(MbrState.Mixed, "MBR and GPT do not match",
                "The disk has partitions in the MBR and also a valid GPT. Purgia cannot tell which one is right, so it does not repair it. A backup of the MBR can be made.");
        if (sane)
            return mark
                ? Is(MbrState.Healthy, "The MBR looks fine", "Make a backup while it does. If a partition disappeared, search for lost partitions.")
                : Is(MbrState.MarkMissing, "The end mark of the MBR is missing", "The partitions are still listed, but Windows ignores the table without the mark. Purgia can put it back.");
        // GPT with ordinary partitions next to the protection (Boot Camp on a Mac): writing the protection again would drop them
        if (main && wholeDisk is null && !mark && protective && MbrSector.IsSane(entries, sectors))
            return Is(MbrState.MarkMissing, "The end mark of the MBR is missing", "The partitions are safe in the GPT, but Windows may show the disk as empty. Purgia can put the mark back.");
        if (main && wholeDisk is null)
            return mark && protective
                ? Is(MbrState.HealthyGpt, "GPT disk, its protective MBR looks fine",
                    "This disk uses the newer GPT. Its MBR only protects it from old programs, the partitions are elsewhere.")
                : Is(MbrState.ProtectiveMissing, "The protective MBR of this GPT disk is damaged",
                    "The partitions are safe in the GPT, but Windows may show the disk as empty. Purgia can write the protective MBR again.");
        if (wholeDisk is null && (backup || protective))
            return Is(MbrState.GptDamaged, "The GPT of this disk is damaged",
                (backup ? "Its backup copy at the end of the disk is still good. " : "") +
                "Purgia repairs only the MBR, and a new MBR would do harm here. Save your files with Lost partitions in File recovery. The free program TestDisk can repair a GPT.");
        if ((wholeDisk ?? FileSystemProbe.Detect(disk.Read(0, (int)Math.Min(FileSystemProbe.HeadBytes, disk.Length / disk.SectorSize * disk.SectorSize)))?.Name) is { } fs)
            return Is(MbrState.NoTable, $"No partition table, the whole disk is one {fs} drive",
                "This is common on USB sticks and memory cards and it is not an error. A partition table would overwrite the start of the drive, so Purgia does not write one.");
        if (entries.All(e => e.IsEmpty))
            return Is(MbrState.Empty, mark ? "The partition table is empty" : "There is no partition table",
                "This is normal on a new disk. If there were partitions, search for them. Don't let Windows initialize or format the disk.");
        return Is(MbrState.Damaged, "The partition table is damaged",
            "It lists partitions that cannot exist on this disk. Restore a backup if you have one, otherwise search for the partitions.");
    }

    /// <summary>Header with the right place and checksum, and a list of partitions with the right checksum</summary>
    private static bool HasGpt(IMbrDisk disk, long lba)
    {
        if (lba < 1) return false;
        var h = disk.Read(lba * disk.SectorSize, disk.SectorSize);
        if (h.Length < 512 || !h.AsSpan(0, 8).SequenceEqual("EFI PART"u8)) return false;
        int size = BinaryPrimitives.ReadInt32LittleEndian(h.AsSpan(12));
        if (size < 92 || size > h.Length || BinaryPrimitives.ReadInt64LittleEndian(h.AsSpan(24)) != lba) return false;
        uint crc = BinaryPrimitives.ReadUInt32LittleEndian(h.AsSpan(16));
        h.AsSpan(16, 4).Clear();
        if (Crc32.Of(h.AsSpan(0, size)) != crc) return false;

        long list = BinaryPrimitives.ReadInt64LittleEndian(h.AsSpan(72));
        long bytes = (long)BinaryPrimitives.ReadUInt32LittleEndian(h.AsSpan(80)) * BinaryPrimitives.ReadUInt32LittleEndian(h.AsSpan(84));
        if (list < 1 || list >= disk.Length / disk.SectorSize || bytes is <= 0 or > 4 << 20) return false;
        var entries = disk.Read(list * disk.SectorSize, (int)bytes);
        return entries.Length == bytes && Crc32.Of(entries) == BinaryPrimitives.ReadUInt32LittleEndian(h.AsSpan(88));
    }
}
