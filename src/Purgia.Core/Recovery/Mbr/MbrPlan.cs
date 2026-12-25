using System.Security.Cryptography;
using Purgia.Core.DiskTest;
using Purgia.Core.Util;

namespace Purgia.Core.Recovery.Mbr;

/// <summary>A change of the first sector that is ready to be written</summary>
/// <param name="Before">What has to be on the disk at that moment, otherwise nothing is written</param>
/// <param name="Notes">What the user should know before saying yes</param>
public sealed record MbrPlan(byte[] Before, byte[] After, IReadOnlyList<string> Notes)
{
    /// <summary>Smaller places without a known partition are not worth a warning</summary>
    private const long NotableGap = 1L << 30;

    /// <summary>Repairs what needs no search: the end mark, or the protective MBR of a GPT disk</summary>
    public static MbrPlan Fix(IMbrDisk disk, MbrCheck check) => check.State switch
    {
        MbrState.MarkMissing => new(check.Sector, MbrSector.WithMark(check.Sector), []),
        MbrState.ProtectiveMissing => new(check.Sector, MbrSector.BuildProtective(check.Sector, disk.Length / disk.SectorSize), []),
        _ => throw new InvalidOperationException("There is nothing to repair this way."),
    };

    /// <summary>Writes found partitions into the table. A healthy table keeps its entries and gets the new ones, any other is made again</summary>
    public static MbrPlan Rebuild(IMbrDisk disk, MbrCheck check, IEnumerable<FoundPartition> chosen)
    {
        if (!check.CanRebuild) throw new InvalidOperationException(check.Title + ". " + check.Advice);
        long sectors = disk.Length / disk.SectorSize;
        var old = MbrSector.Entries(check.Sector);
        bool add = check.State == MbrState.Healthy;
        var parts = chosen.Where(p => !(add && p.InTable)).OrderBy(p => p.Offset).ToList();
        if (parts.FirstOrDefault(p => !IsThere(disk, p)) is { } gone)
            throw new InvalidOperationException($"The partition at {ByteSize.Format(gone.Offset)} is not there any more. Search the disk again.");
        if (parts.Count == 0) throw new InvalidOperationException("Choose at least one partition that is not in the table.");

        var notes = new List<string>();
        var entries = parts.Select(p => ToEntry(p, disk.SectorSize, sectors, old)).ToList();
        if (add)
        {
            var sector = check.Sector;
            foreach (var e in entries)
            {
                var now = MbrSector.Entries(sector);
                if (now.FirstOrDefault(x => !x.IsEmpty && x.Overlaps(e)) is { IsEmpty: false } other)
                    throw new InvalidOperationException(other.IsExtended
                        ? $"The partition at {At(e, disk)} was a logical one, inside an extended partition. The MBR does not list those, so Purgia cannot add it. Save its files with Lost partitions in File recovery."
                        : $"The partition at {At(e, disk)} overlaps one that is in the table now.");
                int free = Array.FindIndex(now, x => x.IsEmpty);
                if (free < 0) throw new InvalidOperationException("The table is full, an MBR has room for four partitions. Save the files with Lost partitions in File recovery.");
                sector = MbrSector.WithEntry(sector, free, e with { Status = 0 });
            }
            return new(check.Sector, Checked(sector, sectors), notes);
        }

        entries = WithExtended(disk, entries, sectors, notes);
        entries = entries.Concat(StillGood(disk, old, entries, sectors)).OrderBy(e => e.Start).ToList();
        if (entries.Count > 4) throw new InvalidOperationException("An MBR has room for four partitions. Choose fewer, the other ones can be read with Lost partitions in File recovery.");
        AddGaps(entries, disk, sectors, notes);
        if (entries.All(e => e.Status != 0x80))
            notes.Add("No partition is marked as the one the PC starts from. If Windows started from this disk, its startup has to be repaired too, see Help.");
        return new(check.Sector, Checked(MbrSector.Build(check.Sector, entries, BitConverter.ToUInt32(RandomNumberGenerator.GetBytes(4)) | 1), sectors), notes);
    }

    /// <summary>The disk can be another one since the search: the boot sector has to be at the start, or for NTFS its copy at the end</summary>
    private static bool IsThere(IMbrDisk disk, FoundPartition p)
    {
        bool Same(long offset) => PartitionFinder.ParseBoot(disk.Read(offset, MbrSector.Size)) is { } b && b.FileSystem == p.FileSystem && b.Bytes == p.Size;
        return Same(p.Offset) || p.FileSystem == "NTFS" && Same(p.Offset + p.Size);
    }

    /// <summary>Entries of a damaged table that lead to a real partition the search does not know, such as Linux or BitLocker</summary>
    private static IEnumerable<MbrEntry> StillGood(IMbrDisk disk, MbrEntry[] old, List<MbrEntry> chosen, long sectors)
    {
        var kept = new List<MbrEntry>();
        foreach (var e in old)
        {
            if (!MbrSector.IsSane([e], sectors) || chosen.Concat(kept).Any(c => c.Overlaps(e))) continue;
            long start = (long)e.Start * disk.SectorSize;
            bool real = e.IsExtended
                ? disk.Read(start, MbrSector.Size) is { Length: MbrSector.Size } t && MbrSector.HasMark(t) && !MbrSector.Entry(t, 0).IsEmpty
                : FileSystemProbe.Detect(disk.Read(start, (int)Math.Min(FileSystemProbe.HeadBytes, (long)e.Count * disk.SectorSize))) is not null;
            // two active partitions are damage too, the chosen one has priority
            if (real) kept.Add(e.Status == 0x80 && (chosen.Concat(kept).Any(c => c.Status == 0x80) || old.Count(o => o.Status == 0x80) > 1) ? e with { Status = 0 } : e);
        }
        return kept;
    }

    private static byte[] Checked(byte[] sector, long sectors) => MbrSector.IsSane(MbrSector.Entries(sector), sectors)
        ? sector
        : throw new InvalidOperationException("The chosen partitions overlap or do not fit on the disk. Choose only those you know.");

    private static MbrEntry ToEntry(FoundPartition p, int sector, long sectors, MbrEntry[] old)
    {
        long start = p.Offset / sector, count = (p.Size + sector - 1) / sector;
        if (p.FileSystem == "NTFS") count++; // the backup boot sector lies behind the last sector NTFS counts
        if (p.Offset % sector != 0 || start == 0) throw new InvalidOperationException($"The partition at {ByteSize.Format(p.Offset)} cannot be in a partition table.");
        if (start + count > sectors) count = sectors - start;
        if (start > uint.MaxValue || count is <= 0 or > uint.MaxValue)
            throw new InvalidOperationException($"The partition at {ByteSize.Format(p.Offset)} is out of reach of an MBR, which ends at 2 TB.");
        bool active = old.Any(e => e.Status == 0x80 && e.Start == start) && old.Count(e => e.Status == 0x80) == 1;
        return new MbrEntry((byte)(active ? 0x80 : 0), p.FileSystem switch { "FAT32" => 0x0C, "FAT" => 0x0E, _ => 0x07 }, (uint)start, (uint)count);
    }

    /// <summary>Logical partitions still have their small tables on the disk; one extended partition over all of them brings them back</summary>
    private static List<MbrEntry> WithExtended(IMbrDisk disk, List<MbrEntry> entries, long sectors, List<string> notes)
    {
        // small tables of an older layout can be there too, so every one is tried as the first and the one that explains the most wins
        (List<MbrEntry> Others, MbrEntry Extended, int Members)? best = null;
        foreach (var first in entries.Select(e => TableBefore(disk, e.Start)).Where(t => t > 0).Distinct().Order())
        {
            var (members, end) = Chain(disk, first);
            if (end <= first || end > sectors || end - first > uint.MaxValue) continue;
            var extended = new MbrEntry(0, 0x0F, (uint)first, (uint)(end - first));
            var rest = entries.Where(e => !members.Contains(e.Start)).ToList();
            if (rest.Count == entries.Count || rest.Any(e => e.Overlaps(extended))) continue;
            if (best is null || rest.Count < best.Value.Others.Count) best = (rest, extended, members.Count);
        }
        if (best is not { } b) return entries;
        notes.Add($"{b.Members} logical {(b.Members == 1 ? "partition is" : "partitions are")} brought back together, in one extended partition.");
        return b.Others.Append(b.Extended).OrderBy(e => e.Start).ToList();
    }

    /// <summary>Sector of the small table that names the partition starting here, 0 = none. It is at most 1 MB in front of it</summary>
    private static long TableBefore(IMbrDisk disk, long start)
    {
        int n = (int)Math.Min(start - 1, (1 << 20) / disk.SectorSize);
        if (n <= 0) return 0;
        var b = disk.Read((start - n) * disk.SectorSize, n * disk.SectorSize);
        for (int i = 0; (i + 1) * disk.SectorSize <= b.Length; i++)
        {
            var s = b.AsSpan(i * disk.SectorSize, MbrSector.Size);
            if (MbrSector.HasMark(s) && MbrSector.Entry(s, 0) is { Type: not 0, Count: > 0 } e && e.Start == n - i) return start - n + i;
        }
        return 0;
    }

    private static (HashSet<long> Starts, long End) Chain(IMbrDisk disk, long first)
    {
        var starts = new HashSet<long>();
        var seen = new HashSet<long>();
        long end = 0;
        for (long table = first; table > 0 && seen.Count < 128 && seen.Add(table);)
        {
            var s = disk.Read(table * disk.SectorSize, MbrSector.Size);
            if (s.Length < MbrSector.Size || !MbrSector.HasMark(s)) break;
            var part = MbrSector.Entry(s, 0);
            var next = MbrSector.Entry(s, 1);
            if (part is { Type: not 0, Count: > 0 })
            {
                starts.Add(table + part.Start);
                end = Math.Max(end, table + part.End);
            }
            table = next.IsExtended && next.Start > 0 ? first + next.Start : 0;
        }
        return (starts, end);
    }

    private static void AddGaps(List<MbrEntry> entries, IMbrDisk disk, long sectors, List<string> notes)
    {
        long at = 0, free = 0;
        foreach (var e in entries.OrderBy(e => e.Start)) { if ((e.Start - at) * disk.SectorSize >= NotableGap) free += e.Start - at; at = Math.Max(at, e.End); }
        if ((sectors - at) * disk.SectorSize >= NotableGap) free += sectors - at;
        if (free > 0)
            notes.Add($"{ByteSize.Format(free * disk.SectorSize)} of the disk will be shown as free. If there was another partition, for example Linux or BitLocker, Purgia did not find it. Don't create a new one there.");
    }

    private static string At(MbrEntry e, IMbrDisk disk) => ByteSize.Format((long)e.Start * disk.SectorSize);

    /// <summary>Lines like "NTFS / exFAT · 100 GB · from 1 MB" for the question before writing</summary>
    public static List<string> Describe(ReadOnlySpan<byte> sector, int sectorSize)
    {
        var lines = new List<string>();
        foreach (var e in MbrSector.Entries(sector))
            if (!e.IsEmpty)
                lines.Add($"{(e.Type == MbrEntry.Protective ? "GPT protection" : e.IsExtended ? "Extended (holds logical partitions)" : FileSystemProbe.MbrTypeName(e.Type))} · " +
                          $"{ByteSize.Format((long)e.Count * sectorSize)} · from {ByteSize.Format((long)e.Start * sectorSize)}{(e.Status == 0x80 ? " · starts the PC" : "")}");
        return lines;
    }
}
