namespace Purgia.Core.Recovery;

/// <summary>RAR archive, version 4 and 5</summary>
internal sealed class RarFormat : CarveFormat
{
    public override string Name => "RAR";
    public override string[] Extensions { get; } = ["rar"];
    public override long MaxSize => MaxMedia;

    public override bool IsHeader(ReadOnlySpan<byte> b) => b.StartsWith("Rar!\u001A"u8);

    private static (long Value, int Len) Vint(CarveReader r, long pos)
    {
        long v = 0;
        for (int i = 0; i < 10; i++)
        {
            int b = r[pos + i];
            if (b < 0) return (-1, 0);
            v |= (long)(b & 0x7F) << (7 * i);
            if ((b & 0x80) == 0) return (v, i + 1);
        }
        return (-1, 0);
    }

    public override CarveHit? Read(CarveReader r)
    {
        if (r.Ascii(0, 6) != "Rar!\u001A\u0007") return null;
        return r[6] switch
        {
            1 when r[7] == 0 => Rar5(r),
            0 => Rar4(r),
            _ => null,
        };
    }

    private static CarveHit? Rar5(CarveReader r)
    {
        long pos = 8, max = Math.Min(r.Limit, MaxMedia);
        int blocks = 0;
        while (pos + 7 <= max && blocks++ < 1_000_000)
        {
            long crc = r.U32LE(pos);
            var (headerSize, hl) = Vint(r, pos + 4);
            if (headerSize is <= 0 or > 2 * 1024 * 1024) return null;
            if (r.Crc32(pos + 4, hl + headerSize) != crc) return null;
            long p = pos + 4 + hl;
            var (type, tl) = Vint(r, p); p += tl;
            var (flags, fl) = Vint(r, p); p += fl;
            if (type is < 1 or > 5 || flags < 0) return null;
            if ((flags & 1) != 0) { var (_, el) = Vint(r, p); p += el; }
            long data = 0;
            if ((flags & 2) != 0) { (data, int dl) = Vint(r, p); if (data < 0) return null; }
            if (blocks == 1 && type != 1) return null; // the main header comes first
            pos += 4 + hl + headerSize + data;
            if (type == 5) return pos <= max ? new CarveHit("rar", "RAR archive", pos) : null;
        }
        return null;
    }

    private static CarveHit? Rar4(CarveReader r)
    {
        long pos = 7, max = Math.Min(r.Limit, MaxMedia);
        int blocks = 0, files = 0;
        while (pos + 7 <= max && blocks++ < 1_000_000)
        {
            int type = r[pos + 2], flags = r.U16LE(pos + 3), size = r.U16LE(pos + 5);
            if (type is < 0x72 or > 0x7B || size < 7)
                return files > 0 && blocks > 2 ? new CarveHit("rar", "RAR archive", pos) : null; // old archives may end without an end block
            if (type is 0x73 or 0x74 && (r.Crc32(pos + 2, size - 2) & 0xFFFF) != r.U16LE(pos))
                return files > 0 ? new CarveHit("rar", "RAR archive", pos) : null;
            if (blocks == 1 && type != 0x73) return null; // the archive header comes first
            long add = (flags & 0x8000) != 0 ? r.U32LE(pos + 7) : 0;
            if (add < 0) return null;
            if (type == 0x74)
            {
                if ((flags & 0x100) != 0) add |= r.U32LE(pos + 32) << 32; // large file: high 32 bits of the packed size
                files++;
            }
            pos += size + add;
            if (type == 0x7B) return pos <= max ? new CarveHit("rar", "RAR archive", pos) : null;
        }
        return null;
    }
}
