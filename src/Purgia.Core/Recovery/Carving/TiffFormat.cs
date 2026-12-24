namespace Purgia.Core.Recovery;

/// <summary>TIFF and the RAW photos based on it</summary>
internal sealed class TiffFormat : CarveFormat
{
    public override string Name => "TIFF / CR2 / NEF / ARW / DNG / PEF";
    public override string[] Extensions { get; } = ["tif", "tiff", "cr2", "nef", "nrw", "arw", "dng", "pef"];

    public override bool IsHeader(ReadOnlySpan<byte> b) => b.StartsWith("II*\0"u8) || b.StartsWith("MM\0*"u8);

    private static readonly int[] TypeSize = { 0, 1, 1, 2, 4, 8, 1, 1, 2, 4, 8, 4, 8, 4 };

    public override CarveHit? Read(CarveReader r)
    {
        bool le = r[0] == 'I';
        if (le ? r.U16LE(2) != 42 : r.U16BE(2) != 42) return null;
        long U16(long p) => le ? r.U16LE(p) : r.U16BE(p);
        long U32(long p) => le ? r.U32LE(p) : r.U32BE(p);
        long max = Math.Min(r.Limit, MaxDocument);

        long end = 8;
        bool image = false, dng = false;
        string make = "";
        var visited = new HashSet<long>();
        var queue = new Queue<long>();
        queue.Enqueue(U32(4));
        while (queue.Count > 0 && visited.Count < 64)
        {
            long ifd = queue.Dequeue();
            if (ifd < 8 || ifd + 2 > max || !visited.Add(ifd)) continue;
            long count = U16(ifd);
            if (count is < 1 or > 1000) { if (visited.Count == 1) return null; continue; }
            end = Math.Max(end, ifd + 2 + count * 12 + 4);
            var offsets = new List<long>();
            var lengths = new List<long>();
            long lastTag = -1;
            for (long i = 0; i < count; i++)
            {
                long e = ifd + 2 + i * 12;
                long tag = U16(e), type = U16(e + 2), n = U32(e + 4);
                if (tag < 0 || type < 0 || n < 0) return null;
                if (visited.Count == 1 && tag <= lastTag) return null; // IFD0 tags must be sorted
                lastTag = tag;
                if (type is < 1 or > 13) continue;
                long bytes = n * TypeSize[type];
                long dataAt = bytes > 4 ? U32(e + 8) : e + 8;
                if (bytes > 4)
                {
                    if (dataAt < 0 || dataAt + bytes > max) continue;
                    end = Math.Max(end, dataAt + bytes);
                }
                long Value(long k) => type == 3 ? U16(dataAt + k * 2) : U32(dataAt + k * 4);
                switch (tag)
                {
                    case 0x010F: make = r.Ascii(dataAt, (int)Math.Min(n, 32)).TrimEnd('\0', ' '); break;
                    case 0x0111 or 0x0144 or 0x0201: // strip / tile / JPEG offsets
                        for (long k = 0; k < Math.Min(n, 100_000); k++) offsets.Add(Value(k));
                        break;
                    case 0x0117 or 0x0145 or 0x0202: // strip / tile / JPEG byte counts
                        for (long k = 0; k < Math.Min(n, 100_000); k++) lengths.Add(Value(k));
                        break;
                    case 0x014A or 0x8769 or 0x8825: // sub-IFDs, EXIF, GPS
                        for (long k = 0; k < Math.Min(n, 16); k++) queue.Enqueue(type == 3 ? U16(dataAt + k * 2) : U32(dataAt + k * 4));
                        break;
                    case 0xC612: dng = true; break;
                }
            }
            for (int k = 0; k < Math.Min(offsets.Count, lengths.Count); k++)
            {
                if (offsets[k] < 8 || lengths[k] <= 0 || offsets[k] + lengths[k] > max) continue;
                end = Math.Max(end, offsets[k] + lengths[k]);
                image = true;
            }
            queue.Enqueue(U32(ifd + 2 + count * 12)); // next IFD in the chain
        }
        if (!image || end > max) return null;

        if (r.Ascii(8, 2) == "CR" || make.StartsWith("Canon", StringComparison.OrdinalIgnoreCase)) return new CarveHit("cr2", "Canon RAW photo", end);
        if (dng) return new CarveHit("dng", "DNG RAW photo", end);
        if (make.StartsWith("NIKON", StringComparison.OrdinalIgnoreCase)) return new CarveHit("nef", "Nikon RAW photo", end);
        if (make.StartsWith("SONY", StringComparison.OrdinalIgnoreCase)) return new CarveHit("arw", "Sony RAW photo", end);
        if (make.StartsWith("PENTAX", StringComparison.OrdinalIgnoreCase)) return new CarveHit("pef", "Pentax RAW photo", end);
        return new CarveHit("tif", "TIFF image", end);
    }
}
