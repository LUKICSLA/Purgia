using System.Buffers.Binary;
using System.Text;
using Microsoft.Win32.SafeHandles;
using Purgia.Core.Util;

namespace Purgia.Core.Recovery;

/// <summary>NTFS recovery from the MFT (read-only), incl. $ATTRIBUTE_LIST files</summary>
public sealed class NtfsVolume : RecoveryVolume
{
    public int RecordSize { get; private set; }
    public long MftLcn { get; private set; }
    public override string FileSystem => "NTFS";
    /// <summary>Includes the backup boot sector after the volume</summary>
    public override long ImageLength => (TotalSectors + 1) * BytesPerSector;

    private List<(long Lcn, long Length)> _mftRuns = new();
    private long _mftSize;

    internal NtfsVolume(SafeFileHandle handle, string source, bool owns, bool isImageFile)
        : base(handle, source, owns, isImageFile) { }

    /// <summary>Opens NTFS only</summary>
    public static new NtfsVolume Open(string driveOrImage) =>
        RecoveryVolume.Open(driveOrImage) as NtfsVolume ?? throw new InvalidDataException("The volume is not NTFS.");

    protected override void Init()
    {
        var boot = ReadRaw(0, 512);
        if (!NtfsBoot.IsNtfs(boot))
            throw new InvalidDataException("The volume is not NTFS.");

        var b = NtfsBoot.Parse(boot) ?? throw new InvalidDataException("Invalid NTFS boot sector.");
        BytesPerSector = b.BytesPerSector;
        ClusterSize = b.ClusterSize;
        TotalSectors = b.Sectors;
        TotalClusters = b.Sectors / b.SectorsPerCluster;
        MftLcn = b.MftLcn;
        RecordSize = b.RecordSize;
        if (RecordSize is < 512 or > 65536) throw new InvalidDataException("Invalid NTFS boot sector.");
        DataOffset = 0;

        // record 0 = $MFT - it tells us where on the disk the MFT lives
        var rec0 = ReadRaw(MftLcn * ClusterSize, RecordSize);
        if (!ApplyFixups(rec0)) throw new InvalidDataException("Corrupted $MFT record.");
        var data = FindAttribute(rec0, 0x80, unnamedOnly: true) ?? throw new InvalidDataException("$MFT has no $DATA attribute.");
        _mftRuns = DecodeRuns(rec0, data.Offset);
        _mftSize = BinaryPrimitives.ReadInt64LittleEndian(rec0.AsSpan(data.Offset + 0x30));
        if (!KnowsWholeMft && FindAttribute(rec0, 0x20, unnamedOnly: false) is { } list) AddMftPieces(rec0, list);
    }

    /// <summary>False = a part of the MFT is somewhere on the disk, but its place is not known</summary>
    public bool KnowsWholeMft => _mftRuns.Sum(r => r.Length) * ClusterSize >= RecordCount * RecordSize;

    /// <summary>The runs of a very fragmented MFT continue in other records, and the attribute list says in which.
    /// Every such record lies in a part of the MFT that is known by then</summary>
    private void AddMftPieces(byte[] rec0, AttrRef list)
    {
        byte[] entries;
        if (list.NonResident)
        {
            long size = Math.Clamp(BinaryPrimitives.ReadInt64LittleEndian(rec0.AsSpan(list.Offset + 0x30)), 0, 1 << 20);
            using var all = new MemoryStream();
            foreach (var (lcn, length) in DecodeRuns(rec0, list.Offset))
            {
                if (lcn < 0 || all.Length >= size) break;
                all.Write(ReadRaw(lcn * ClusterSize, (int)Math.Min(length * ClusterSize, size - all.Length)));
            }
            entries = all.ToArray();
        }
        else
        {
            int start = list.Offset + BinaryPrimitives.ReadUInt16LittleEndian(rec0.AsSpan(list.Offset + 0x14));
            int length = BinaryPrimitives.ReadInt32LittleEndian(rec0.AsSpan(list.Offset + 0x10));
            if (length <= 0 || start + length > rec0.Length) return;
            entries = rec0.AsSpan(start, length).ToArray();
        }

        var pieces = new SortedDictionary<long, long>(); // first cluster of the piece -> record
        for (int e = 0; e + 0x18 <= entries.Length;)
        {
            int length = BinaryPrimitives.ReadUInt16LittleEndian(entries.AsSpan(e + 4));
            if (length < 0x18) break;
            if (BinaryPrimitives.ReadUInt32LittleEndian(entries.AsSpan(e)) == 0x80 && entries[e + 6] == 0)
                pieces[BinaryPrimitives.ReadInt64LittleEndian(entries.AsSpan(e + 8))] = BinaryPrimitives.ReadInt64LittleEndian(entries.AsSpan(e + 0x10)) & 0xFFFFFFFFFFFF;
            e += length;
        }
        foreach (var (vcn, number) in pieces)
        {
            if (vcn == 0) continue; // in record 0
            if (vcn != _mftRuns.Sum(r => r.Length) || ReadRecord(number) is not { } rec
                || FindAttribute(rec, 0x80, unnamedOnly: true) is not { NonResident: true } data
                || BinaryPrimitives.ReadInt64LittleEndian(rec.AsSpan(data.Offset + 0x10)) != vcn) return;
            _mftRuns.AddRange(DecodeRuns(rec, data.Offset));
        }
    }

    /// <summary>Where the MFT lies (LCN, clusters)</summary>
    internal IReadOnlyList<(long Lcn, long Length)> MftRuns => _mftRuns;

    public long RecordCount => _mftSize / RecordSize;

    // ------------------------------------------------------------------ record structure

    internal static bool ApplyFixups(byte[] rec) => NtfsRecord.IsFile(rec) && NtfsRecord.Fix(rec);

    internal readonly record struct AttrRef(int Offset, bool NonResident);

    internal static AttrRef? FindAttribute(byte[] rec, uint type, bool unnamedOnly)
    {
        foreach (var a in Attributes(rec))
        {
            if (BinaryPrimitives.ReadUInt32LittleEndian(rec.AsSpan(a)) != type) continue;
            if (unnamedOnly && rec[a + 9] != 0) continue;
            return new AttrRef(a, rec[a + 8] != 0);
        }
        return null;
    }

    internal static IEnumerable<int> Attributes(byte[] rec)
    {
        int off = NtfsRecord.FirstAttribute(rec);
        for (int guard = 0; guard < 512 && NtfsRecord.Attribute(rec, off, out _, out int length); guard++)
        {
            yield return off;
            off += length;
        }
    }

    /// <summary>Decodes data runs; LCN -1 = sparse</summary>
    internal static List<(long Lcn, long Length)> DecodeRuns(byte[] rec, int attrOffset)
    {
        var runs = new List<(long, long)>();
        int size = Math.Min(BinaryPrimitives.ReadInt32LittleEndian(rec.AsSpan(attrOffset + 4)), rec.Length - attrOffset);
        var reader = new NtfsRuns(rec.AsSpan(attrOffset, size));
        while (reader.Next(out long lcn, out long length)) runs.Add((lcn, length));
        return runs;
    }

    // ------------------------------------------------------------------ $Bitmap (cluster allocation)

    protected override void LoadBitmap()
    {
        if (Bitmap is not null) return;
        var rec = ReadRecord(6);
        if (rec is null) { Bitmap = Array.Empty<byte>(); return; }
        var data = FindAttribute(rec, 0x80, true);
        if (data is null) { Bitmap = Array.Empty<byte>(); return; }
        long size = BinaryPrimitives.ReadInt64LittleEndian(rec.AsSpan(data.Value.Offset + 0x30));
        long needed = TotalClusters / 8 + 1; // a damaged record can claim any size
        var ms = new MemoryStream((int)Math.Clamp(size, 0, Math.Min(needed, 1 << 30)));
        foreach (var (lcn, len) in DecodeRuns(rec, data.Value.Offset))
        {
            if (len <= 0 || ms.Length >= needed) break;
            long bytes = Math.Min(len, (needed - ms.Length) / ClusterSize + 1) * ClusterSize;
            if (lcn < 0) ms.Write(new byte[bytes]);
            else
                for (long done = 0; done < bytes; done += 1 << 20)
                    ms.Write(ReadAround(lcn * ClusterSize + done, (int)Math.Min(1 << 20, bytes - done)));
        }
        Bitmap = ms.ToArray();
    }

    // ------------------------------------------------------------------ MFT

    private byte[]? ReadRecord(long number)
    {
        long offset = number * RecordSize;
        long vcnByte = 0;
        foreach (var (lcn, len) in _mftRuns)
        {
            long runBytes = len * ClusterSize;
            if (offset < vcnByte + runBytes)
            {
                if (lcn < 0) return null;
                var rec = ReadRaw(lcn * ClusterSize + (offset - vcnByte), RecordSize);
                return ApplyFixups(rec) ? rec : null;
            }
            vcnByte += runBytes;
        }
        return null;
    }

    /// <summary>A piece of a $DATA attribute</summary>
    private sealed record DataSegment(long StartVcn, long Size, List<(long Lcn, long Length)> Runs, bool Unsupported);

    /// <summary>State collected while reading the MFT</summary>
    private sealed class ScanState
    {
        public readonly Dictionary<long, (string Name, long Parent)> Dirs = new();
        public readonly List<(DeletedFile File, long Parent)> Found = new();
        /// <summary>Deleted base records with an $ATTRIBUTE_LIST</summary>
        public readonly Dictionary<long, (string? Name, long Parent, DateTime Modified, DataSegment? First)> WithAttrList = new();
        /// <summary>Names from deleted extension records</summary>
        public readonly Dictionary<long, (string Name, long Parent, int Score)> ExtNames = new();
        /// <summary>$DATA pieces from deleted extension records</summary>
        public readonly Dictionary<long, List<DataSegment>> ExtSegments = new();
    }

    /// <summary>Reads the whole MFT and returns the deleted files</summary>
    public override List<DeletedFile> Scan(RecoveryProgress progress, CancellationToken ct, int maxResults = 250_000)
    {
        LiveLog.Section($"File recovery: reading the MFT ({RecordCount:N0} records, cluster {ClusterSize} B)");
        if (!KnowsWholeMft) LiveLog.Warn("A part of the MFT was not found, so some deleted files are missing in the list. The deep scan does not need the MFT.");
        LoadBitmap();
        progress.RecordsTotal = RecordCount;

        var st = new ScanState();
        const int chunkRecords = 1024;
        long recNo = 0;

        foreach (var (lcn, len) in _mftRuns)
        {
            if (len <= 0 || lcn >= TotalClusters) continue; // damaged
            long runBytes = Math.Min(len, TotalClusters) * ClusterSize;
            for (long pos = 0; pos < runBytes && recNo < RecordCount; pos += (long)chunkRecords * RecordSize)
            {
                ct.ThrowIfCancellationRequested();
                int bytes = (int)Math.Min((long)chunkRecords * RecordSize, runBytes - pos);
                byte[] chunk = lcn < 0 ? new byte[bytes] : ReadAround(lcn * ClusterSize + pos, bytes);
                for (int o = 0; o + RecordSize <= bytes; o += RecordSize, recNo++)
                {
                    if (recNo >= RecordCount) break;
                    var rec = new byte[RecordSize];
                    Buffer.BlockCopy(chunk, o, rec, 0, RecordSize);
                    ParseRecord(rec, recNo, st, maxResults);
                }
                progress.RecordsDone = recNo;
                progress.Found = st.Found.Count;
                if ((recNo & 0x3FFF) < chunkRecords)
                    LiveLog.Scan($"MFT: {recNo:N0} / {RecordCount:N0} records · {st.Found.Count:N0} deleted files found");
            }
        }

        WarnUnreadable();
        int merged = MergeAttributeLists(st);

        // paths and overwrite estimate
        var result = new List<DeletedFile>(st.Found.Count);
        foreach (var (file, parent) in st.Found)
        {
            file.Folder = BuildPath(parent, st.Dirs);
            Evaluate(file);
            if (file.Note?.Contains("missing") == true && file.Chance == RecoveryChance.Excellent) file.Chance = RecoveryChance.Partial;
            result.Add(file);
        }
        LiveLog.Done($"Done: {result.Count:N0} deleted files, " +
                     $"{result.Count(f => f.Chance == RecoveryChance.Excellent):N0} with an excellent chance of recovery" +
                     (merged > 0 ? $" · {merged:N0} large fragmented files reassembled from extension records" : ""));
        return result;
    }

    private static (string Name, long Parent, int Score)? ReadFileName(byte[] rec, int a)
    {
        int v = a + BinaryPrimitives.ReadUInt16LittleEndian(rec.AsSpan(a + 0x14));
        if (v + 0x42 > rec.Length) return null;
        int nameLen = rec[v + 0x40];
        int ns = rec[v + 0x41];
        if (v + 0x42 + nameLen * 2 > rec.Length) return null;
        int score = ns switch { 1 => 3, 3 => 3, 0 => 2, _ => 1 }; // Win32 > POSIX > DOS 8.3
        return (Encoding.Unicode.GetString(rec, v + 0x42, nameLen * 2),
                (long)(BinaryPrimitives.ReadUInt64LittleEndian(rec.AsSpan(v)) & 0xFFFFFFFFFFFF), score);
    }

    private static DataSegment ReadSegment(byte[] rec, int a)
    {
        long startVcn = BinaryPrimitives.ReadInt64LittleEndian(rec.AsSpan(a + 0x10));
        long size = startVcn == 0 ? BinaryPrimitives.ReadInt64LittleEndian(rec.AsSpan(a + 0x30)) : -1;
        ushort aflags = BinaryPrimitives.ReadUInt16LittleEndian(rec.AsSpan(a + 0x0C));
        bool unsupported = (aflags & 0x0001) != 0 || (aflags & 0x4000) != 0; // compressed / encrypted
        return new DataSegment(startVcn, size, DecodeRuns(rec, a), unsupported);
    }

    private void ParseRecord(byte[] rec, long recNo, ScanState st, int maxResults)
    {
        if (!ApplyFixups(rec)) return;
        ushort flags = BinaryPrimitives.ReadUInt16LittleEndian(rec.AsSpan(0x16));
        bool inUse = (flags & 1) != 0, isDir = (flags & 2) != 0;

        long baseRef = (long)(BinaryPrimitives.ReadUInt64LittleEndian(rec.AsSpan(0x20)) & 0xFFFFFFFFFFFF);
        if (baseRef != 0)
        {
            // extension record - remember the $DATA pieces of deleted files
            if (inUse) return;
            foreach (var a in Attributes(rec))
            {
                uint t = BinaryPrimitives.ReadUInt32LittleEndian(rec.AsSpan(a));
                if (t == 0x30 && rec[a + 8] == 0 && ReadFileName(rec, a) is { } fn)
                {
                    if (!st.ExtNames.TryGetValue(baseRef, out var cur) || fn.Score > cur.Score) st.ExtNames[baseRef] = fn;
                    continue;
                }
                if (t != 0x80 || rec[a + 9] != 0 || rec[a + 8] == 0) continue;
                if (!st.ExtSegments.TryGetValue(baseRef, out var list)) st.ExtSegments[baseRef] = list = new();
                list.Add(ReadSegment(rec, a));
            }
            return;
        }

        string? name = null;
        long parent = -1;
        DateTime modified = DateTime.MinValue;
        int bestNs = -1;
        AttrRef? data = null;
        bool hasAttrList = false;

        foreach (var a in Attributes(rec))
        {
            uint type = BinaryPrimitives.ReadUInt32LittleEndian(rec.AsSpan(a));
            bool nonRes = rec[a + 8] != 0;
            if (type == 0x10 && !nonRes)
            {
                int v = a + BinaryPrimitives.ReadUInt16LittleEndian(rec.AsSpan(a + 0x14));
                if (v + 0x10 <= rec.Length)
                    modified = FromFileTime(BinaryPrimitives.ReadInt64LittleEndian(rec.AsSpan(v + 0x08)));
            }
            else if (type == 0x20) hasAttrList = true;
            else if (type == 0x30 && !nonRes && ReadFileName(rec, a) is { } fn && fn.Score > bestNs)
            {
                bestNs = fn.Score;
                name = fn.Name;
                parent = fn.Parent;
            }
            else if (type == 0x80 && rec[a + 9] == 0 && data is null)
            {
                data = new AttrRef(a, nonRes);
            }
        }

        if (name is null)
        {
            // the name may live in an extension record of a long attribute list
            if (!isDir && !inUse && hasAttrList && recNo >= 24)
                st.WithAttrList[recNo] = (null, -1, modified, data is { NonResident: true } dn ? ReadSegment(rec, dn.Offset) : null);
            return;
        }
        if (isDir) { st.Dirs[recNo] = (name, parent); return; }
        if (inUse || st.Found.Count >= maxResults) return;
        if (recNo < 24) return; // system metafiles

        if (data is null)
        {
            // the $DATA attribute lives entirely in extension records
            if (hasAttrList) st.WithAttrList[recNo] = (name, parent, modified, null);
            return;
        }

        var d = data.Value;
        if (!d.NonResident)
        {
            int len = BinaryPrimitives.ReadInt32LittleEndian(rec.AsSpan(d.Offset + 0x10));
            int vo = BinaryPrimitives.ReadUInt16LittleEndian(rec.AsSpan(d.Offset + 0x14));
            if (len <= 0 || d.Offset + vo + len > rec.Length) return;
            st.Found.Add((new DeletedFile
            {
                RecordNumber = recNo, Name = name, Size = len, ModifiedUtc = modified, IsResident = true,
                ResidentData = rec.AsSpan(d.Offset + vo, len).ToArray(),
            }, parent));
            return;
        }

        var seg = ReadSegment(rec, d.Offset);
        if (seg.StartVcn != 0) return;
        if (hasAttrList)
        {
            // more pieces may follow - merged after the scan
            st.WithAttrList[recNo] = (name, parent, modified, seg);
            return;
        }
        if (seg.Size <= 0) return;
        st.Found.Add((new DeletedFile
        {
            RecordNumber = recNo, Name = name, Size = seg.Size, ModifiedUtc = modified, Runs = seg.Runs,
            Chance = seg.Unsupported ? RecoveryChance.Unsupported : RecoveryChance.Excellent,
        }, parent));
    }

    /// <summary>Joins $DATA pieces in VCN order</summary>
    private int MergeAttributeLists(ScanState st)
    {
        int merged = 0;
        foreach (var (recNo, entry) in st.WithAttrList)
        {
            var (name, parent, modified, first) = entry;
            bool unnamed = false;
            if (name is null)
            {
                if (st.ExtNames.TryGetValue(recNo, out var fn)) (name, parent) = (fn.Name, fn.Parent);
                else { name = $"MFT record {recNo}"; parent = -1; unnamed = true; } // the name attribute was removed
            }
            var segments = new List<DataSegment>();
            if (first is not null) segments.Add(first);
            if (st.ExtSegments.TryGetValue(recNo, out var ext)) segments.AddRange(ext);
            segments = segments.GroupBy(s => s.StartVcn).Select(g => g.First()).OrderBy(s => s.StartVcn).ToList();
            if (segments.Count == 0 || segments[0].StartVcn != 0 || segments[0].Size <= 0) continue;

            var runs = new List<(long, long)>();
            long vcn = 0;
            bool gap = false;
            foreach (var s in segments)
            {
                if (s.StartVcn != vcn) { gap = true; break; } // a piece is missing (its record was reused)
                runs.AddRange(s.Runs);
                vcn += s.Runs.Sum(r => r.Length);
            }
            var file = new DeletedFile
            {
                RecordNumber = recNo, Name = name, Size = segments[0].Size, ModifiedUtc = modified, Runs = runs,
                Chance = segments.Any(s => s.Unsupported) ? RecoveryChance.Unsupported : RecoveryChance.Excellent,
                Note = $"reassembled from {segments.Count} MFT records ({runs.Count:N0} fragments)" + (gap ? " – a part is missing" : ""),
            };
            long needed = (file.Size + ClusterSize - 1) / ClusterSize;
            if (gap && vcn < needed) file.Runs.Add((-1, needed - vcn)); // the missing part is read as zeros
            if (unnamed) file = WithDetectedType(file);
            st.Found.Add((file, parent));
            merged++;
        }
        return merged;
    }

    /// <summary>Extension from content for an unnamed file</summary>
    private DeletedFile WithDetectedType(DeletedFile f)
    {
        string ext = "bin";
        try
        {
            var head = ReadFileRange(f, 0, 64);
            if (CarveFormats.LooksLikeHeader(head) &&
                CarveFormats.TryCarve(new CarveReader((o, n) => ReadFileRange(f, o, n), 0, f.Size)) is { } hit) ext = hit.Extension;
        }
        catch { }
        return new DeletedFile
        {
            RecordNumber = f.RecordNumber, Name = f.Name + "." + ext, Size = f.Size, ModifiedUtc = f.ModifiedUtc, Runs = f.Runs,
            Chance = f.Chance, Note = (f.Note is null ? "" : f.Note + " · ") + "original name not preserved",
        };
    }

    private static string BuildPath(long parent, Dictionary<long, (string Name, long Parent)> dirs)
    {
        var parts = new List<string>();
        var seen = new HashSet<long>();
        long cur = parent;
        while (cur != 5 && cur >= 0 && seen.Add(cur) && parts.Count < 64) // 5 = root
        {
            if (!dirs.TryGetValue(cur, out var d)) { parts.Add("?"); break; }
            parts.Add(d.Name);
            cur = d.Parent;
        }
        parts.Reverse();
        return "\\" + string.Join('\\', parts);
    }
}
