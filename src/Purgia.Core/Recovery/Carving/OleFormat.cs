using System.Buffers.Binary;
using System.Text;

namespace Purgia.Core.Recovery;

/// <summary>Office 97-2003 and other files in an OLE2 container</summary>
internal sealed class OleFormat : CarveFormat
{
    public override string Name => "DOC / XLS / PPT / MSG";
    public override string[] Extensions { get; } = ["doc", "xls", "ppt", "msg", "vsd", "pub", "ole"];

    public override bool IsHeader(ReadOnlySpan<byte> b) => b[0] == 0xD0 && b[1] == 0xCF && b[2] == 0x11 && b[3] == 0xE0;

    public override CarveHit? Read(CarveReader r)
    {
        if (r.U64LE(0) != unchecked((long)0xE11AB1A1E011CFD0UL)) return null;
        int shift = r.U16LE(0x1E);
        if (shift is not (9 or 12)) return null;
        int sector = 1 << shift;
        long fatSectors = r.U32LE(0x2C);
        if (fatSectors <= 0) return null;
        if (fatSectors > 109) throw new UnknownVariantException(); // larger files need DIFAT chains - not carved
        int perSector = sector / 4;
        var fat = new List<long>();
        long maxSector = -1;
        for (int i = 0; i < fatSectors; i++)
        {
            long s = r.U32LE(0x4C + i * 4);
            if (s < 0 || s >= 0xFFFFFFFA) return null;
            maxSector = Math.Max(maxSector, s);
            var bytes = r.ReadBytes((s + 1) * sector, sector);
            if (bytes.Length != sector) return null;
            for (int k = 0; k < perSector; k++)
                fat.Add(BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(k * 4)));
        }
        for (int i = fat.Count - 1; i >= 0; i--)
            if (fat[i] != 0xFFFFFFFF) { maxSector = Math.Max(maxSector, i); break; }
        long length = (maxSector + 2) * sector;
        if (length > Math.Min(r.Limit, MaxDocument)) return null;

        // stream names in the directory decide the type
        var names = new StringBuilder();
        long dir = r.U32LE(0x30);
        for (int guard = 0; guard < 64 && dir >= 0 && dir < fat.Count; guard++)
        {
            var d = r.ReadBytes((dir + 1) * sector, sector);
            for (int e = 0; e + 128 <= d.Length; e += 128)
            {
                int nl = BinaryPrimitives.ReadUInt16LittleEndian(d.AsSpan(e + 64));
                if (nl is > 2 and <= 64) names.Append(Encoding.Unicode.GetString(d, e, nl - 2)).Append('|');
            }
            long next = fat[(int)dir];
            if (next >= 0xFFFFFFFA) break;
            dir = next;
        }
        var n = names.ToString();
        if (n.Contains("WordDocument")) return new CarveHit("doc", "Word 97–2003 document", length);
        if (n.Contains("Workbook") || n.Contains("Book|")) return new CarveHit("xls", "Excel 97–2003 workbook", length);
        if (n.Contains("PowerPoint Document")) return new CarveHit("ppt", "PowerPoint 97–2003 presentation", length);
        if (n.Contains("__substg1.0_")) return new CarveHit("msg", "Outlook message", length);
        return new CarveHit("ole", "OLE compound file", length);
    }
}
