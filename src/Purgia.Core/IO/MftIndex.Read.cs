using System.Buffers.Binary;
using Purgia.Core.Recovery;

namespace Purgia.Core.IO;

public partial class MftIndex
{
    private void Read(NtfsVolume volume, Action<long, long>? progress, CancellationToken ct)
    {
        int size = volume.RecordSize, chunk = Math.Max(ChunkBytes / size * size, size);
        long total = volume.RecordCount, recNo = 0;
        var pieces = new List<(long Offset, int Length)>();
        long left = total * size;
        foreach (var (lcn, length) in volume.MftRuns)
        {
            long bytes = Math.Min(length * volume.ClusterSize, left);
            if (lcn < 0 && bytes > 0) throw new InvalidDataException("Sparse MFT.");
            for (long pos = 0; pos < bytes; pos += chunk) pieces.Add((lcn * volume.ClusterSize + pos, (int)Math.Min(chunk, bytes - pos)));
            left -= bytes;
        }
        if (pieces.Any(p => p.Length % size != 0)) throw new InvalidDataException("An MFT record is split between two fragments.");

        // the disk reads the next piece while this one is parsed
        Task<byte[]>? next = null;
        try
        {
            for (int i = 0; i < pieces.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                var data = next is null ? volume.ReadRaw(pieces[i].Offset, pieces[i].Length) : next.GetAwaiter().GetResult();
                next = null;
                if (i + 1 < pieces.Count) { var p = pieces[i + 1]; next = Task.Run(() => volume.ReadRaw(p.Offset, p.Length), CancellationToken.None); }
                for (int o = 0; o < pieces[i].Length; o += size) Parse(data.AsSpan(o, size), (int)recNo++);
                progress?.Invoke(recNo, total);
            }
        }
        finally
        {
            try { next?.Wait(); } catch { } // the volume must not be closed under a running read
        }
    }

    private static ushort U16(ReadOnlySpan<byte> s, int o) => BinaryPrimitives.ReadUInt16LittleEndian(s[o..]);
    private static uint U32(ReadOnlySpan<byte> s, int o) => BinaryPrimitives.ReadUInt32LittleEndian(s[o..]);
    private static long I64(ReadOnlySpan<byte> s, int o) => BinaryPrimitives.ReadInt64LittleEndian(s[o..]);

    private void Parse(Span<byte> r, int recNo)
    {
        if (!NtfsRecord.IsFile(r))
        {
            if (r[0] == 'B' && r[1] == 'A') BadRecords++; // BAAD
            return; // never used
        }
        var flags = U16(r, 0x16);
        if ((flags & 1) == 0) return; // deleted
        if (!NtfsRecord.Fix(r)) { BadRecords++; return; }

        // long files continue in extension records, everything there belongs to the base record
        long baseRef = I64(r, 0x20) & 0xFFFFFFFFFFFF;
        long owner = baseRef != 0 ? baseRef : recNo;
        if (owner >= _rec.Length) { BadRecords++; return; }
        int id = (int)owner;
        if (baseRef == 0) _rec[id] |= Rec.InUse | ((flags & 2) != 0 ? Rec.Directory : 0);

        int off = NtfsRecord.FirstAttribute(r);
        for (int guard = 0; guard < 512 && NtfsRecord.Attribute(r, off, out uint type, out int len); guard++)
        {
            var a = r.Slice(off, len);
            off += len;
            bool nonResident = a[8] != 0;
            var value = ReadOnlySpan<byte>.Empty;
            if (!nonResident)
            {
                long start = U16(a, 0x14), count = U32(a, 0x10);
                if (start + count > a.Length) continue;
                value = a.Slice((int)start, (int)count);
            }
            switch (type)
            {
                case 0x10 when value.Length >= 0x24: // $STANDARD_INFORMATION
                    _written[id] = I64(value, 0x08);
                    _attributes[id] = U32(value, 0x20);
                    break;
                case 0x30 when value.Length >= 0x42: // $FILE_NAME
                    AddName(id, value);
                    break;
                case 0x80 when a[9] == 0: // unnamed $DATA = the content
                    if (nonResident && a.Length >= 0x40 && _layout is not null) AddRuns(ref _layout[id], a);
                    if (!nonResident) _size[id] = value.Length;
                    else if (a.Length >= 0x38 && I64(a, 0x10) == 0) _size[id] = I64(a, 0x30); // only the first piece knows the size
                    break;
                case 0xC0: // $REPARSE_POINT
                    uint tag = value.Length >= 4 ? U32(value, 0) : 0;
                    if (tag == WofTag) break;
                    _rec[id] |= (tag & CloudTagMask) == CloudTag ? Rec.Cloud : Rec.Link;
                    break;
            }
        }
    }

    /// <summary>Adds the data runs of one piece of a file; the pieces come in the order of the records, which is nearly always the order in the file</summary>
    private static void AddRuns(ref FileLayout file, ReadOnlySpan<byte> a)
    {
        var runs = new NtfsRuns(a);
        while (runs.Next(out long lcn, out long length))
            if (lcn >= 0) file.Add(lcn, length); // not sparse
    }

    private void AddName(int record, ReadOnlySpan<byte> v)
    {
        int length = v[0x40];
        if (v[0x41] == 2 || length == 0 || 0x42 + length * 2 > v.Length) return; // 2 = the short 8.3 name of a file that has a long one too
        long parent = I64(v, 0) & 0xFFFFFFFFFFFF;
        if (parent >= _rec.Length) return;
        _nameRecord.Add(record);
        _nameParent.Add((int)parent);
        _nameStart.Add(_chars.Count);
        _nameLength.Add((byte)length);
        for (int i = 0; i < length; i++) _chars.Add((char)U16(v, 0x42 + i * 2));
    }

    /// <summary>Counting sort of the names by parent folder</summary>
    private void Sort()
    {
        _first = new int[_rec.Length + 1];
        _nameOf = new int[_rec.Length];
        Array.Fill(_nameOf, -1);
        bool Listed(int n)
        {
            int rec = _nameRecord[n], parent = _nameParent[n];
            if (rec < FirstUserRecord || (_rec[rec] & Rec.InUse) == 0) return false; // the root and NTFS's own files
            if (parent != RootRecord && parent < FirstUserRecord) return false;        // $Extend
            if ((_rec[rec] & Rec.Directory) != 0 && _nameOf[rec] >= 0 && _nameOf[rec] != n) return false; // a folder has one place
            return true;
        }
        int listed = 0;
        for (int n = 0; n < _nameRecord.Count; n++)
        {
            if (!Listed(n)) { _nameParent[n] = -1; continue; }
            int rec = _nameRecord[n];
            if (_nameOf[rec] < 0)
            {
                _nameOf[rec] = n;
                if ((_rec[rec] & Rec.Directory) != 0) DirectoryCount++; else FileCount++;
            }
            _first[_nameParent[n] + 1]++;
            listed++;
        }
        for (int i = 0; i < _rec.Length; i++) _first[i + 1] += _first[i];
        _order = new int[listed];
        var next = (int[])_first.Clone();
        for (int n = 0; n < _nameRecord.Count; n++)
            if (_nameParent[n] >= 0) _order[next[_nameParent[n]]++] = n;
    }

    /// <summary>Whether programs see cloud files as links depends on Windows and its version, so one is asked about</summary>
    private void DecideCloudFiles()
    {
        bool? files = null, folders = null;
        for (int rec = FirstUserRecord; rec < _rec.Length; rec++)
        {
            if ((_rec[rec] & Rec.Cloud) == 0 || _nameOf[rec] < 0) continue;
            ref var answer = ref (_rec[rec] & Rec.Directory) != 0 ? ref folders : ref files;
            if (answer is null)
            {
                try { answer = SafeWalker.IsReparsePoint(File.GetAttributes(PathOf(_nameOf[rec]))); }
                catch (Exception ex) when (SafeWalker.IsIoNoise(ex)) { _rec[rec] |= Rec.Link; continue; } // deleted meanwhile - the next one decides
            }
            if (answer.Value) _rec[rec] |= Rec.Link;
        }
    }
}
