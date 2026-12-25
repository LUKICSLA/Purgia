using System.Buffers.Binary;
using System.Text;
using Purgia.Core.IO;

namespace Purgia.Core.Analysis;

/// <summary>Word, Excel and PowerPoint 97-2003 (compound files): summary information read and cleaned in place</summary>
public static class OleMetadata
{
    private static readonly byte[] Signature = { 0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1 };
    private const uint EndOfChain = 0xFFFFFFFE, FreeSect = 0xFFFFFFFF;

    /// <summary>A stream of a compound file: where each of its bytes is in the file</summary>
    public sealed class CompoundFile
    {
        private readonly byte[] _d;
        private readonly int _sector, _mini;
        private readonly uint[] _fat;
        private readonly uint[] _miniFat;
        private readonly uint _cutoff;
        private readonly List<(string Name, int Type, uint Start, long Size)> _entries = new();
        private readonly List<long> _miniStreamSectors;

        public CompoundFile(byte[] d)
        {
            _d = d;
            if (d.Length < 512 || !d.AsSpan(0, 8).SequenceEqual(Signature)) throw new InvalidDataException("Not a compound file.");
            _sector = 1 << BinaryPrimitives.ReadUInt16LittleEndian(d.AsSpan(0x1E));
            _mini = 1 << BinaryPrimitives.ReadUInt16LittleEndian(d.AsSpan(0x20));
            if (_sector is not (512 or 4096)) throw new InvalidDataException("Unsupported sector size.");
            uint numFat = U32(0x2C), firstDir = U32(0x30), firstMini = U32(0x3C), numMini = U32(0x40), firstDifat = U32(0x44);
            _cutoff = U32(0x38);

            // FAT sectors from the header DIFAT and its continuation sectors
            var fatSectors = new List<uint>();
            for (int i = 0; i < 109 && fatSectors.Count < numFat; i++) fatSectors.Add(U32(0x4C + i * 4));
            uint difat = firstDifat;
            int guard = 0;
            while (fatSectors.Count < numFat && difat < FreeSect - 1 && guard++ < 10000)
            {
                long off = Offset(difat);
                int per = _sector / 4 - 1;
                for (int i = 0; i < per && fatSectors.Count < numFat; i++) fatSectors.Add(U32At(off + i * 4));
                difat = U32At(off + per * 4);
            }
            var fat = new List<uint>();
            foreach (var s in fatSectors)
            {
                long off = Offset(s);
                for (int i = 0; i < _sector / 4; i++) fat.Add(U32At(off + i * 4));
            }
            _fat = fat.ToArray();
            var mini = new List<uint>();
            foreach (var s in Chain(firstMini).Take((int)numMini))
            {
                long off = Offset(s);
                for (int i = 0; i < _sector / 4; i++) mini.Add(U32At(off + i * 4));
            }
            _miniFat = mini.ToArray();
            foreach (var s in Chain(firstDir))
            {
                long off = Offset(s);
                for (int i = 0; i < _sector / 128; i++)
                {
                    long e = off + i * 128;
                    int nameLen = BinaryPrimitives.ReadUInt16LittleEndian(d.AsSpan((int)e + 0x40));
                    int type = d[e + 0x42];
                    var name = nameLen >= 2 ? Encoding.Unicode.GetString(d, (int)e, Math.Min(64, nameLen) - 2) : "";
                    _entries.Add((name, type, U32At(e + 0x74), (long)U32At(e + 0x78)));
                }
            }
            var root = _entries.FirstOrDefault(x => x.Type == 5);
            _miniStreamSectors = Chain(root.Start).Select(Offset).ToList();
        }

        private uint U32(int at) => BinaryPrimitives.ReadUInt32LittleEndian(_d.AsSpan(at));
        private uint U32At(long at) => at + 4 <= _d.Length ? BinaryPrimitives.ReadUInt32LittleEndian(_d.AsSpan((int)at)) : FreeSect;
        private long Offset(uint sector) => (long)(sector + 1) * _sector;

        private IEnumerable<uint> Chain(uint start)
        {
            int guard = 0;
            for (uint s = start; s < _fat.Length && s != EndOfChain && guard++ < 1_000_000; s = _fat[s]) yield return s;
        }

        private IEnumerable<uint> MiniChain(uint start)
        {
            int guard = 0;
            for (uint s = start; s < _miniFat.Length && s != EndOfChain && guard++ < 1_000_000; s = _miniFat[s]) yield return s;
        }

        /// <summary>A stream or a folder of this name is anywhere in the file</summary>
        public bool Has(string name) => _entries.Any(e => e.Type is 1 or 2 && e.Name == name);

        /// <summary>File offset of every byte of a stream, in runs</summary>
        public List<(long FileOffset, int Length)>? Map(string name)
        {
            var e = _entries.FirstOrDefault(x => x.Type == 2 && x.Name == name);
            if (e.Name is null) return null;
            var runs = new List<(long, int)>();
            long left = e.Size;
            if (e.Size < _cutoff)
            {
                foreach (var ms in MiniChain(e.Start))
                {
                    long pos = (long)ms * _mini;
                    int sector = (int)(pos / _sector);
                    if (sector >= _miniStreamSectors.Count) break;
                    int n = (int)Math.Min(_mini, left);
                    runs.Add((_miniStreamSectors[sector] + pos % _sector, n));
                    if ((left -= n) <= 0) break;
                }
            }
            else
                foreach (var s in Chain(e.Start))
                {
                    int n = (int)Math.Min(_sector, left);
                    runs.Add((Offset(s), n));
                    if ((left -= n) <= 0) break;
                }
            return runs;
        }

        public byte[]? Read(string name)
        {
            var runs = Map(name);
            if (runs is null) return null;
            var ms = new MemoryStream();
            foreach (var (off, len) in runs) if (off + len <= _d.Length) ms.Write(_d, (int)off, len);
            return ms.ToArray();
        }

        /// <summary>Writes stream bytes back to their places in the file buffer</summary>
        public void Write(string name, byte[] data)
        {
            var runs = Map(name) ?? throw new InvalidDataException("Stream not found.");
            int pos = 0;
            foreach (var (off, len) in runs)
            {
                Array.Copy(data, pos, _d, off, Math.Min(len, data.Length - pos));
                pos += len;
                if (pos >= data.Length) break;
            }
        }
    }

    public const string Summary = "\u0005SummaryInformation", DocSummary = "\u0005DocumentSummaryInformation";

    // property ids
    private static readonly Dictionary<int, (string Label, bool Personal)> SummaryIds = new()
    {
        [2] = ("Title", false), [3] = ("Subject", false), [4] = ("Author", true), [5] = ("Keywords", false), [6] = ("Comments", true),
        [7] = ("Template", false), [8] = ("Last saved by", true), [9] = ("Revision", false), [11] = ("Last printed", true),
        [12] = ("Created", false), [13] = ("Modified", false), [18] = ("Application", false),
    };
    private static readonly Dictionary<int, (string Label, bool Personal)> DocIds = new() { [14] = ("Manager", true), [15] = ("Company", true), [2] = ("Category", false) };
    private static readonly int[] BlankSummary = { 3, 4, 5, 6, 7, 8, 11 }, BlankDoc = { 14, 15 };

    /// <summary>Properties of one set of a property-set stream: id -> (offset of the value in the stream, type)</summary>
    /// <param name="custom">The second set, with the fields the user or a company added</param>
    public static List<(int Id, int Offset, uint Type)> Properties(byte[] s, bool custom = false)
    {
        var list = new List<(int, int, uint)>();
        int at = custom ? 64 : 44;
        if (s.Length < at + 4 || BinaryPrimitives.ReadUInt16LittleEndian(s) != 0xFFFE || custom && BinaryPrimitives.ReadUInt32LittleEndian(s.AsSpan(24)) < 2) return list;
        int set = (int)BinaryPrimitives.ReadUInt32LittleEndian(s.AsSpan(at));
        if (set < 0 || set + 8 > s.Length) return list;
        int count = (int)BinaryPrimitives.ReadUInt32LittleEndian(s.AsSpan(set + 4));
        for (int i = 0; i < count && set + 8 + i * 8 + 8 <= s.Length; i++)
        {
            int id = (int)BinaryPrimitives.ReadUInt32LittleEndian(s.AsSpan(set + 8 + i * 8));
            int off = set + (int)BinaryPrimitives.ReadUInt32LittleEndian(s.AsSpan(set + 12 + i * 8));
            if (off < 0 || off + 4 > s.Length) continue;
            list.Add((id, off, BinaryPrimitives.ReadUInt32LittleEndian(s.AsSpan(off)) & 0xFFFF));
        }
        return list;
    }

    private static int CodePage(byte[] s, List<(int Id, int Offset, uint Type)> props)
    {
        var cp = props.FirstOrDefault(p => p.Id == 1);
        return cp.Offset > 0 && cp.Offset + 6 <= s.Length ? BinaryPrimitives.ReadUInt16LittleEndian(s.AsSpan(cp.Offset + 4)) : 1252;
    }

    /// <summary>Names of the custom fields (property 0 is their list)</summary>
    private static Dictionary<int, string> CustomNames(byte[] s, List<(int Id, int Offset, uint Type)> props, int codePage)
    {
        var names = new Dictionary<int, string>();
        int at = props.FirstOrDefault(p => p.Id == 0).Offset;
        if (at <= 0) return names;
        uint count = BinaryPrimitives.ReadUInt32LittleEndian(s.AsSpan(at));
        at += 4;
        for (uint i = 0; i < count && at + 8 <= s.Length; i++)
        {
            int id = (int)BinaryPrimitives.ReadUInt32LittleEndian(s.AsSpan(at));
            long bytes = BinaryPrimitives.ReadUInt32LittleEndian(s.AsSpan(at + 4)) * (codePage == 1200 ? 2L : 1L);
            at += 8;
            if (bytes > s.Length - at) break;
            names[id] = Encode(codePage).GetString(s, at, (int)bytes).TrimEnd('\0');
            at += (int)(codePage == 1200 ? (bytes + 3) & ~3L : bytes);
        }
        return names;
    }

    private static Encoding Encode(int codePage) => codePage == 65001 ? Encoding.UTF8 : codePage == 1200 ? Encoding.Unicode : Encoding.Latin1;

    /// <summary>Bytes of a number, date or yes/no; 0 = another type</summary>
    private static int FixedSize(uint type) => type switch { 2 or 11 => 2, 3 or 4 or 19 => 4, 5 or 20 or 21 or 64 => 8, _ => 0 };

    private static string? Value(byte[] s, int off, uint type, int codePage)
    {
        try
        {
            switch (type)
            {
                case 30: // VT_LPSTR
                {
                    int n = (int)BinaryPrimitives.ReadUInt32LittleEndian(s.AsSpan(off + 4));
                    if (n <= 0 || off + 8 + n > s.Length) return "";
                    return Encode(codePage).GetString(s, off + 8, n).TrimEnd('\0').Trim();
                }
                case 31: // VT_LPWSTR
                {
                    int n = (int)BinaryPrimitives.ReadUInt32LittleEndian(s.AsSpan(off + 4));
                    if (n <= 0 || off + 8 + n * 2 > s.Length) return "";
                    return Encoding.Unicode.GetString(s, off + 8, n * 2).TrimEnd('\0').Trim();
                }
                case 64: // VT_FILETIME
                {
                    long ft = BinaryPrimitives.ReadInt64LittleEndian(s.AsSpan(off + 4));
                    if (ft <= 0) return null;
                    // edit time is a duration, dates are after 1980
                    var t = DateTime.FromFileTimeUtc(ft);
                    return t.Year < 1980 ? null : t.ToLocalTime().ToString("yyyy-MM-dd HH:mm");
                }
                case 3: return BinaryPrimitives.ReadInt32LittleEndian(s.AsSpan(off + 4)).ToString();
                default: return null;
            }
        }
        catch (ArgumentOutOfRangeException) { return null; }
    }

    /// <summary>Custom fields of the document summary that have a value</summary>
    internal static List<MetaField> CustomFields(byte[] s)
    {
        var list = new List<MetaField>();
        var props = Properties(s, custom: true);
        int cp = CodePage(s, props);
        var names = CustomNames(s, props, cp);
        foreach (var (id, off, type) in props.Where(c => c.Id > 1 && names.ContainsKey(c.Id)))
        {
            int size = FixedSize(type);
            bool set = size == 0 || off + 4 + size <= s.Length && s.AsSpan(off + 4, size).IndexOfAnyExcept((byte)0) >= 0;
            var value = Value(s, off, type, cp) ?? (size > 0 ? "yes" : null); // a kind of number that is not worth decoding
            if (set && value is { Length: > 0 }) list.Add(new MetaField("Custom: " + names[id], value, true));
        }
        return list;
    }

    /// <summary>Overwrites the values of these properties and of all custom fields with zeros; true = there was something</summary>
    internal static bool Blank(byte[] s, int[] ids)
    {
        bool changed = false;
        // 0 and 1 of the custom set describe the others
        foreach (var (_, off, type) in Properties(s).Where(x => ids.Contains(x.Id)).Concat(Properties(s, custom: true).Where(x => x.Id > 1)).ToList())
        {
            int start = off + 4, length = FixedSize(type);
            if (type is 30 or 31 && off + 8 <= s.Length)
            {
                start = off + 8;
                length = (int)BinaryPrimitives.ReadUInt32LittleEndian(s.AsSpan(off + 4)) * (type == 31 ? 2 : 1);
            }
            if (length <= 0 || length > s.Length - start || s.AsSpan(start, length).IndexOfAnyExcept((byte)0) < 0) continue;
            s.AsSpan(start, length).Clear();
            changed = true;
        }
        return changed;
    }

    public static void Inspect(string path, DocMeta m)
    {
        var cf = new CompoundFile(File.ReadAllBytes(path));
        foreach (var (stream, ids) in new[] { (Summary, SummaryIds), (DocSummary, DocIds) })
        {
            var s = cf.Read(stream);
            if (s is null) continue;
            var props = Properties(s);
            int cp = CodePage(s, props);
            foreach (var (id, off, type) in props)
                if (ids.TryGetValue(id, out var info) && Value(s, off, type, cp) is { Length: > 0 } v)
                    m.Fields.Add(new MetaField(info.Label, v, info.Personal));
            if (stream == DocSummary) m.Fields.AddRange(CustomFields(s));
        }
        if (cf.Has("_xmlsignatures") || cf.Has("_signatures")) m.MarkSigned();
        if (m.Kind.StartsWith("Word", StringComparison.Ordinal))
            m.Warnings.Add("Word 97-2003 can keep more names inside the text (tracked changes, comments) - save it as .docx for a complete clean");
    }

    /// <summary>Blanks author, last saved by, company, manager, comments, template, print date and custom fields in place (string lengths kept)</summary>
    public static (bool, string?) Clean(string path)
    {
        var d = File.ReadAllBytes(path);
        var cf = new CompoundFile(d);
        bool changed = false;
        foreach (var (stream, blank) in new[] { (Summary, BlankSummary), (DocSummary, BlankDoc) })
        {
            var s = cf.Read(stream);
            if (s is null) continue;
            if (Blank(s, blank)) { cf.Write(stream, s); changed = true; }
        }
        if (!changed) return (false, null);
        SafeReplace.Write(path, d);
        return (true, null);
    }
}
