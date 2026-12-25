using System.Text;
using Microsoft.Win32.SafeHandles;
using Purgia.Core.Util;

namespace Purgia.Core.Recovery;

/// <summary>FAT12/16/32 and exFAT recovery incl. long names and deleted folders; layout verified by content</summary>
public sealed class FatVolume : RecoveryVolume
{
    private enum FatKind { Fat12, Fat16, Fat32, ExFat }

    private readonly byte[] _boot;
    private FatKind _kind;
    private long _fatOffset;
    private int _numFats;
    private long _fatBytes;        // of one copy
    private long _rootDirOffset;   // FAT12/16 fixed root directory
    private int _rootDirBytes;
    private uint _rootCluster;     // FAT32 / exFAT
    private uint[] _fat = Array.Empty<uint>();
    private uint _bitmapCluster;   // exFAT allocation bitmap
    private long _bitmapLength;

    internal FatVolume(SafeFileHandle handle, string source, bool owns, bool isImageFile, byte[] boot)
        : base(handle, source, owns, isImageFile) => _boot = boot;

    public override string FileSystem => _kind switch
    {
        FatKind.Fat12 => "FAT12", FatKind.Fat16 => "FAT16", FatKind.Fat32 => "FAT32", _ => "exFAT",
    };

    /// <summary>Heuristic test of a FAT boot sector</summary>
    internal static bool LooksLikeFat(byte[] b)
    {
        if (b[510] != 0x55 || b[511] != 0xAA) return false;
        int bps = U16(b, 0x0B), spc = b[0x0D], reserved = U16(b, 0x0E), fats = b[0x10];
        return bps is 512 or 1024 or 2048 or 4096 && spc > 0 && (spc & (spc - 1)) == 0 && reserved > 0 && fats is 1 or 2
               && (b[0] == 0xEB || b[0] == 0xE9);
    }

    protected override void Init()
    {
        var b = _boot;
        if (Encoding.ASCII.GetString(b, 3, 8) == "EXFAT   ")
        {
            _kind = FatKind.ExFat;
            if (b[0x6C] is < 9 or > 12 || b[0x6D] > 25 - b[0x6C]) throw new InvalidDataException("Invalid exFAT boot sector.");
            BytesPerSector = 1 << b[0x6C];
            ClusterSize = BytesPerSector << b[0x6D];
            TotalSectors = I64(b, 0x48);
            _fatOffset = (long)U32(b, 0x50) * BytesPerSector;
            _numFats = b[0x6E];
            _fatBytes = (long)U32(b, 0x54) * BytesPerSector;
            DataOffset = (long)U32(b, 0x58) * BytesPerSector;
            TotalClusters = U32(b, 0x5C);
            _rootCluster = U32(b, 0x60);
            if (BytesPerSector is < 512 or > 4096 || ClusterSize > 32 << 20 || TotalClusters <= 0)
                throw new InvalidDataException("Invalid exFAT boot sector.");
        }
        else
        {
            BytesPerSector = U16(b, 0x0B);
            int spc = b[0x0D];
            ClusterSize = BytesPerSector * spc;
            int reserved = U16(b, 0x0E);
            _numFats = b[0x10];
            int rootEntries = U16(b, 0x11);
            long total = U16(b, 0x13);
            if (total == 0) total = U32(b, 0x20);
            long fatSize = U16(b, 0x16);
            if (fatSize == 0) fatSize = U32(b, 0x24);
            TotalSectors = total;
            int rootSectors = (rootEntries * 32 + BytesPerSector - 1) / BytesPerSector;
            long dataStart = reserved + _numFats * fatSize + rootSectors;
            if (fatSize == 0 || dataStart >= total) throw new InvalidDataException("Invalid FAT boot sector.");
            TotalClusters = (total - dataStart) / spc;
            _kind = TotalClusters < 4085 ? FatKind.Fat12 : TotalClusters < 65525 ? FatKind.Fat16 : FatKind.Fat32;
            _fatOffset = (long)reserved * BytesPerSector;
            _fatBytes = fatSize * BytesPerSector;
            _rootDirOffset = (reserved + _numFats * fatSize) * (long)BytesPerSector;
            _rootDirBytes = rootSectors * BytesPerSector;
            _rootCluster = _kind == FatKind.Fat32 ? U32(b, 0x2C) : 0;
            DataOffset = dataStart * BytesPerSector;
        }
        LoadFat();
        if (_kind == FatKind.ExFat) FindExFatBitmap();
    }

    // ------------------------------------------------------------------ FAT and allocation

    private void LoadFat()
    {
        long entries = TotalClusters + 2;
        int entryBytes = _kind switch { FatKind.Fat12 => 0, FatKind.Fat16 => 2, _ => 4 };
        long bytes = _kind == FatKind.Fat12 ? (entries * 3 + 1) / 2 : entries * entryBytes;
        if (bytes > 1L << 30) throw new InvalidDataException("The FAT is too large.");
        var raw = ReadAround(_fatOffset, (int)bytes);
        if (UnreadableBytes is > 0 and var lost && _numFats > 1) // the second copy of the table is there for this
        {
            var copy = ReadAround(_fatOffset + _fatBytes, (int)bytes);
            if (UnreadableBytes - lost < lost) raw = copy;
        }
        _fat = new uint[entries];
        for (long i = 0; i < entries; i++)
        {
            _fat[i] = _kind switch
            {
                FatKind.Fat12 => (i & 1) == 0
                    ? (uint)(raw[i * 3 / 2] | (raw[i * 3 / 2 + 1] & 0x0F) << 8)
                    : (uint)((raw[i * 3 / 2] >> 4) | raw[i * 3 / 2 + 1] << 4),
                FatKind.Fat16 => U16(raw, (int)(i * 2)),
                FatKind.Fat32 => U32(raw, (int)(i * 4)) & 0x0FFFFFFF,
                _ => U32(raw, (int)(i * 4)),
            };
        }
    }

    private byte[] ReadFolder(long lcn, int count) => ReadAround(ClusterOffset(lcn), count * ClusterSize);

    private bool IsEndOfChain(uint v) => _kind switch
    {
        FatKind.Fat12 => v >= 0xFF7,
        FatKind.Fat16 => v >= 0xFFF7,
        FatKind.Fat32 => v >= 0x0FFFFFF7,
        _ => v >= 0xFFFFFFF7,
    };

    private bool ValidCluster(long c) => c >= 2 && c < TotalClusters + 2;

    /// <summary>FAT cluster chain, null if broken</summary>
    private List<long>? Chain(uint start, long maxClusters)
    {
        var list = new List<long>();
        var seen = new HashSet<long>();
        long c = start;
        while (ValidCluster(c) && list.Count < maxClusters)
        {
            if (!seen.Add(c)) return null;
            list.Add(c);
            uint next = _fat[c];
            if (IsEndOfChain(next)) return list;
            if (next == 0) return null;
            c = next;
        }
        return list.Count == maxClusters ? list : null;
    }

    private static List<(long, long)> ToRuns(List<long> clusters)
    {
        var runs = new List<(long, long)>();
        foreach (var c in clusters)
        {
            long lcn = c - 2;
            if (runs.Count > 0 && runs[^1].Item1 + runs[^1].Item2 == lcn) runs[^1] = (runs[^1].Item1, runs[^1].Item2 + 1);
            else runs.Add((lcn, 1));
        }
        return runs;
    }

    protected override void LoadBitmap()
    {
        if (Bitmap is not null) return;
        var bits = new byte[(TotalClusters + 7) / 8];
        if (_kind == FatKind.ExFat && _bitmapCluster >= 2)
        {
            var b = ReadChainBytes(_bitmapCluster, _bitmapLength, contiguousFallback: true);
            Array.Copy(b, bits, Math.Min(b.Length, bits.Length));
        }
        else
        {
            for (long lcn = 0; lcn < TotalClusters; lcn++)
                if (_fat[lcn + 2] != 0) bits[lcn >> 3] |= (byte)(1 << (int)(lcn & 7));
        }
        Bitmap = bits;
    }

    /// <summary>Reads by chain; optionally contiguous if broken</summary>
    private byte[] ReadChainBytes(uint start, long length, bool contiguousFallback)
    {
        long clusters = Math.Max(1, (length + ClusterSize - 1) / ClusterSize);
        var chain = Chain(start, clusters);
        var runs = chain is not null ? ToRuns(chain) : contiguousFallback ? ContiguousLayout(start - 2, clusters) : new();
        var ms = new MemoryStream();
        foreach (var (lcn, len) in runs)
            if (lcn >= 0 && lcn + len <= TotalClusters) ms.Write(ReadFolder(lcn, (int)len));
        var all = ms.ToArray();
        return all.Length > length ? all.AsSpan(0, (int)length).ToArray() : all;
    }

    /// <summary>Live directory: follow its chain</summary>
    private byte[] ReadLiveDirectory(uint start)
    {
        // a damaged chain must not fill the memory: exFAT allows 256 MB, FAT 2 MB
        var chain = Chain(start, Math.Clamp((256L << 20) / ClusterSize, 1, 65536)) ?? new List<long> { start };
        var ms = new MemoryStream();
        foreach (var (lcn, len) in ToRuns(chain)) ms.Write(ReadFolder(lcn, (int)len));
        return ms.ToArray();
    }

    // ------------------------------------------------------------------ scanning

    private RecoveryProgress? _progress;
    private List<DeletedFile> _found = new();
    private HashSet<uint> _visitedDirs = new();
    private int _maxResults;
    private CancellationToken _ct;

    public override List<DeletedFile> Scan(RecoveryProgress progress, CancellationToken ct, int maxResults = 250_000)
    {
        LiveLog.Section($"File recovery: reading {FileSystem} directories ({ByteSize.Format(TotalClusters * ClusterSize)}, cluster {ClusterSize} B)");
        LoadBitmap();
        _progress = progress;
        _found = new List<DeletedFile>();
        _visitedDirs = new HashSet<uint>();
        _maxResults = maxResults;
        _ct = ct;
        progress.RecordsTotal = 0;
        progress.RecordsDone = 0;

        if (_kind == FatKind.ExFat)
            ScanExFatDirectory(ReadLiveDirectory(_rootCluster), "", 0, false);
        else
        {
            var root = _kind == FatKind.Fat32 ? ReadLiveDirectory(_rootCluster) : ReadAround(_rootDirOffset, _rootDirBytes);
            ScanFatDirectory(root, "", 0, false);
        }

        WarnUnreadable();
        foreach (var f in _found) Evaluate(f);
        LiveLog.Done($"Done: {_found.Count:N0} deleted files, {_found.Count(f => f.Chance == RecoveryChance.Excellent):N0} with an excellent chance of recovery");
        return _found;
    }

    private void Add(DeletedFile f)
    {
        if (_found.Count >= _maxResults) return;
        _found.Add(f);
        if (_progress is not null) _progress.Found = _found.Count;
    }

    // ---------------- FAT12/16/32

    private static string DosName(byte[] d, int e)
    {
        string name = Encoding.Latin1.GetString(d, e, 8).TrimEnd();
        string ext = Encoding.Latin1.GetString(d, e + 8, 3).TrimEnd();
        // NT case flags: lower-case 8.3 name
        if ((d[e + 0x0C] & 0x08) != 0) name = name.ToLowerInvariant();
        if ((d[e + 0x0C] & 0x10) != 0) ext = ext.ToLowerInvariant();
        return ext.Length > 0 ? name + "." + ext : name;
    }

    private static DateTime DosTime(ushort date, ushort time)
    {
        try
        {
            if (date == 0) return DateTime.MinValue;
            var local = new DateTime(1980 + (date >> 9), Math.Max(1, (date >> 5) & 15), Math.Max(1, date & 31),
                time >> 11, (time >> 5) & 63, Math.Min(59, (time & 31) * 2), DateTimeKind.Local);
            return local.ToUniversalTime();
        }
        catch { return DateTime.MinValue; }
    }

    private static string LfnPart(byte[] d, int e)
    {
        var sb = new StringBuilder(13);
        foreach (var (o, n) in new[] { (1, 5), (14, 6), (28, 2) })
            for (int i = 0; i < n; i++)
            {
                char c = (char)U16(d, e + o + i * 2);
                if (c == '\0' || c == '￿') return sb.ToString();
                sb.Append(c);
            }
        return sb.ToString();
    }

    private static bool PlausibleEntry(byte[] d, int e)
    {
        byte b0 = d[e], attr = d[e + 11];
        if (b0 == 0x00 || b0 == 0xE5) return true;
        if (attr == 0x0F) return true;
        if ((attr & 0xC0) != 0 || b0 < 0x20) return false;
        for (int i = 0; i < 11; i++)
            if (d[e + i] < 0x20 || "\"*+,/:;<=>?[\\]|".IndexOf((char)d[e + i]) >= 0) return false;
        return true;
    }

    /// <summary>Deleted directory: read contiguously while it looks like one</summary>
    private byte[] ReadDeletedFatDirectory(uint start)
    {
        long lcn = start - 2;
        var ms = new MemoryStream();
        for (int i = 0; i < 256 && lcn + i < TotalClusters; i++)
        {
            if (IsClusterUsed(lcn + i)) break; // overwritten by something else
            var c = ReadFolder(lcn + i, 1);
            if (i == 0 && !(c[0] == '.' && c[32] == '.' && c[33] == '.')) break; // must start with "." and ".."
            bool ok = true, end = false;
            for (int e = 0; e + 32 <= c.Length; e += 32)
            {
                if (c[e] == 0x00) { end = true; break; }
                if (!PlausibleEntry(c, e)) { ok = false; break; }
            }
            if (!ok) break;
            ms.Write(c);
            if (end) break;
        }
        return ms.ToArray();
    }

    private void ScanFatDirectory(byte[] d, string path, int depth, bool parentDeleted)
    {
        var lfn = new List<string>();
        bool lfnDeleted = false;
        for (int e = 0; e + 32 <= d.Length; e += 32)
        {
            _ct.ThrowIfCancellationRequested();
            byte b0 = d[e];
            if (b0 == 0x00) break;
            byte attr = d[e + 11];
            bool deleted = b0 == 0xE5;
            if (attr == 0x0F)
            {
                if (lfn.Count == 0) lfnDeleted = deleted;
                lfn.Add(LfnPart(d, e));
                lfnDeleted &= deleted;
                continue;
            }
            if (!PlausibleEntry(d, e)) { lfn.Clear(); continue; }
            if ((attr & 0x08) != 0 && (attr & 0x10) == 0) { lfn.Clear(); continue; } // volume label

            string shortName = DosName(d, e);
            if (shortName is "." or "..") { lfn.Clear(); continue; }
            string? longName = lfn.Count > 0 && lfnDeleted == deleted ? string.Concat(Enumerable.Reverse(lfn)) : null;
            lfn.Clear();
            string name = longName is { Length: > 0 } ? longName : deleted ? "_" + shortName[1..] : shortName;

            uint cluster = U16(d, e + 0x1A);
            ushort hi = U16(d, e + 0x14);
            if (_kind == FatKind.Fat32) cluster |= (uint)hi << 16;
            long size = U32(d, e + 0x1C);
            bool isDir = (attr & 0x10) != 0;
            bool isDeleted = deleted || parentDeleted;

            if (isDir)
            {
                if (isDeleted && MayLackHighWord(hi)) cluster = PickFolderCluster(cluster);
                if (!ValidCluster(cluster) || depth >= 32 || !_visitedDirs.Add(cluster)) continue;
                var sub = deleted || parentDeleted ? ReadDeletedFatDirectory(cluster) : ReadLiveDirectory(cluster);
                if (_progress is not null) _progress.RecordsDone++;
                LiveLog.Scan($"{(isDeleted ? "Deleted folder" : "Folder")} {path}\\{name}");
                ScanFatDirectory(sub, path + "\\" + name, depth + 1, isDeleted);
                continue;
            }
            if (!isDeleted || size <= 0) continue;

            if (MayLackHighWord(hi))
                cluster = PickStartCluster(cluster, size, Path.GetExtension(name).TrimStart('.').ToLowerInvariant());
            var file = MakeFile(name, path, size, cluster, DosTime(U16(d, e + 0x18), U16(d, e + 0x16)), chain: null);
            Add(file);
        }
    }

    /// <summary>Windows clears the high half of the first cluster when it deletes something on FAT32</summary>
    private bool MayLackHighWord(ushort high) => _kind == FatKind.Fat32 && high == 0 && TotalClusters + 2 > 0xFFFF;

    /// <summary>The first entry of a folder, ".", still holds its whole cluster number</summary>
    private uint PickFolderCluster(uint low)
    {
        for (uint h = 0; ((long)h << 16) < TotalClusters + 2; h++)
        {
            uint c = low | (h << 16);
            if (!ValidCluster(c) || IsClusterUsed(c - 2)) continue;
            var d = ReadFolder(c - 2, 1);
            if (d[0] == '.' && d[1] == ' ' && (d[11] & 0x10) != 0 && d[32] == '.' && d[33] == '.'
                && (U16(d, 0x1A) | (uint)U16(d, 0x14) << 16) == c) return c;
        }
        return low;
    }

    /// <summary>FAT32 high word cleared by Windows: try all, pick the matching content</summary>
    private uint PickStartCluster(uint low, long size, string ext)
    {
        uint best = low;
        int bestScore = -1;
        for (uint h = 0; ((long)h << 16) < TotalClusters + 2; h++)
        {
            uint c = low | (h << 16);
            if (!ValidCluster(c) || IsClusterUsed(c - 2)) continue;
            var head = ReadFolder(c - 2, 1);
            int score = 0;
            if (CarveFormats.LooksLikeHeader(head.AsSpan(0, Math.Min(32, head.Length))))
            {
                score = 1;
                var hit = CarveFormats.TryCarve(new CarveReader((o, n) => ReadRaw(DataOffset + o, n), (c - 2) * (long)ClusterSize, size));
                if (hit is { } x && CarveFormats.SameFamily(x.Extension, ext)) score = 3;
            }
            if (score > bestScore) { bestScore = score; best = c; }
            if (score == 3) break;
        }
        return best;
    }

    private DeletedFile MakeFile(string name, string path, long size, uint cluster, DateTime modified, List<(long, long)>? chain)
    {
        if (!ValidCluster(cluster))
            return new DeletedFile { Name = name, Folder = path.Length == 0 ? "\\" : path, Size = size, ModifiedUtc = modified, Note = "the first cluster is unknown" };
        var ext = Path.GetExtension(name).TrimStart('.').ToLowerInvariant();
        var (runs, note) = ChooseLayout(cluster - 2, size, ext, chain);
        return new DeletedFile
        {
            RecordNumber = cluster, Name = name, Folder = path.Length == 0 ? "\\" : path, Size = size,
            ModifiedUtc = modified, Runs = runs, Note = note,
        };
    }

    // ---------------- exFAT

    private void FindExFatBitmap()
    {
        var root = ReadLiveDirectory(_rootCluster);
        for (int e = 0; e + 32 <= root.Length; e += 32)
        {
            if (root[e] == 0x00) break;
            if (root[e] == 0x81 && (root[e + 1] & 1) == 0) // first allocation bitmap
            {
                _bitmapCluster = U32(root, e + 0x14);
                _bitmapLength = Math.Clamp(I64(root, e + 0x18), 0, (TotalClusters + 7) / 8); // one bit per cluster, anything else is damage
                return;
            }
        }
        throw new InvalidDataException("exFAT allocation bitmap not found.");
    }

    private static DateTime ExFatTime(uint ts, byte utcOffset)
    {
        var t = DosTime((ushort)(ts >> 16), (ushort)ts);
        if (t == DateTime.MinValue) return t;
        if ((utcOffset & 0x80) != 0)
        {
            // the timestamp is local time with a known offset (15-minute steps)
            int off = (sbyte)((utcOffset & 0x7F) << 1) >> 1;
            var local = DateTime.SpecifyKind(t.ToLocalTime(), DateTimeKind.Unspecified);
            return DateTime.SpecifyKind(local.AddMinutes(-15 * off), DateTimeKind.Utc);
        }
        return t;
    }

    private void ScanExFatDirectory(byte[] d, string path, int depth, bool parentDeleted)
    {
        int e = 0;
        while (e + 32 <= d.Length)
        {
            _ct.ThrowIfCancellationRequested();
            byte t = d[e];
            if (t == 0x00) break;
            if ((t & 0x7F) != 0x05) { e += 32; continue; } // not a file entry (0x85 in use / 0x05 deleted)
            bool deleted = (t & 0x80) == 0;
            int secondary = d[e + 1];
            int setEnd = e + 32 * (secondary + 1);
            if (secondary < 2 || secondary > 18 || setEnd > d.Length) { e += 32; continue; }
            int s = e + 32;
            if ((d[s] & 0x7F) != 0x40) { e += 32; continue; } // stream extension
            byte flags = d[s + 1];
            bool noFatChain = (flags & 2) != 0;
            int nameLen = d[s + 3];
            uint first = U32(d, s + 0x14);
            long dataLen = I64(d, s + 0x18);

            var sb = new StringBuilder(nameLen);
            for (int n = s + 32; n < setEnd && sb.Length < nameLen; n += 32)
            {
                if ((d[n] & 0x7F) != 0x41) break;
                for (int i = 0; i < 15 && sb.Length < nameLen; i++) sb.Append((char)U16(d, n + 2 + i * 2));
            }
            string name = sb.Length > 0 ? sb.ToString() : $"_{first}";
            ushort attr = U16(d, e + 4);
            bool isDir = (attr & 0x10) != 0;
            bool isDeleted = deleted || parentDeleted;
            var modified = ExFatTime(U32(d, e + 0x0C), d[e + 0x17]);
            e = setEnd;

            long clusters = Math.Max(1, (dataLen + ClusterSize - 1) / ClusterSize);
            if (isDir)
            {
                if (!ValidCluster(first) || depth >= 32 || dataLen <= 0 || dataLen > 256L << 20 || !_visitedDirs.Add(first)) continue;
                var sub = noFatChain ? ReadContiguous(first, dataLen) : ReadChainBytes(first, dataLen, contiguousFallback: isDeleted);
                if (_progress is not null) _progress.RecordsDone++;
                LiveLog.Scan($"{(isDeleted ? "Deleted folder" : "Folder")} {path}\\{name}");
                ScanExFatDirectory(sub, path + "\\" + name, depth + 1, isDeleted);
                continue;
            }
            if (!isDeleted || dataLen <= 0) continue;

            List<(long, long)>? chain = null;
            if (noFatChain) chain = ContiguousLayout(first - 2, clusters);
            else if (ValidCluster(first) && Chain(first, clusters) is { } ch && ch.Count == clusters) chain = ToRuns(ch);
            var file = MakeFile(name, path, dataLen, first, modified, chain);
            if (noFatChain && file.Note is null) file.Note = "contiguous (exFAT NoFatChain)";
            Add(file);
        }
    }

    private byte[] ReadContiguous(uint start, long length)
    {
        long clusters = Math.Max(1, (length + ClusterSize - 1) / ClusterSize);
        if (start - 2 + clusters > TotalClusters) return Array.Empty<byte>();
        var b = ReadAround(ClusterOffset(start - 2), (int)Math.Min(length, int.MaxValue));
        return b;
    }
}
