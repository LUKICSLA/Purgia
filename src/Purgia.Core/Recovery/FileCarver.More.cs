namespace Purgia.Core.Recovery;

/// <summary>Carving of audio, archives, databases, Photoshop and TIFF-based RAW photos</summary>
public static partial class CarveFormats
{
    // ------------------------------------------------------------------ MP3

    private static readonly int[][] Mp3Bitrates =
    {
        new[] { 0, 32, 64, 96, 128, 160, 192, 224, 256, 288, 320, 352, 384, 416, 448 }, // MPEG1 L1
        new[] { 0, 32, 48, 56, 64, 80, 96, 112, 128, 160, 192, 224, 256, 320, 384 },    // MPEG1 L2
        new[] { 0, 32, 40, 48, 56, 64, 80, 96, 112, 128, 160, 192, 224, 256, 320 },     // MPEG1 L3
        new[] { 0, 32, 48, 56, 64, 80, 96, 112, 128, 144, 160, 176, 192, 224, 256 },    // MPEG2 L1
        new[] { 0, 8, 16, 24, 32, 40, 48, 56, 64, 80, 96, 112, 128, 144, 160 },         // MPEG2 L2 / L3
    };

    private static readonly int[][] Mp3Rates =
    {
        new[] { 11025, 12000, 8000 },  // MPEG2.5
        Array.Empty<int>(),
        new[] { 22050, 24000, 16000 }, // MPEG2
        new[] { 44100, 48000, 32000 }, // MPEG1
    };

    /// <summary>MPEG audio frame length, key = version/layer/rate (frames of one stream share it), or 0</summary>
    internal static (int Length, int Key) Mp3Frame(CarveReader r, long pos)
    {
        int b0 = r[pos], b1 = r[pos + 1], b2 = r[pos + 2];
        if (b0 != 0xFF || b1 < 0 || (b1 & 0xE0) != 0xE0 || b2 < 0) return (0, 0);
        int version = (b1 >> 3) & 3, layer = (b1 >> 1) & 3;
        int bitrateIdx = b2 >> 4, rateIdx = (b2 >> 2) & 3, pad = (b2 >> 1) & 1;
        if (version == 1 || layer == 0 || bitrateIdx is 0 or 15 || rateIdx == 3) return (0, 0);
        int rate = Mp3Rates[version][rateIdx];
        bool mpeg1 = version == 3;
        int table = mpeg1 ? 3 - layer : layer == 3 ? 3 : 4; // layer bits: 3 = L1, 2 = L2, 1 = L3
        int bitrate = Mp3Bitrates[table][bitrateIdx] * 1000;
        int len = layer == 3
            ? (12 * bitrate / rate + pad) * 4
            : (layer == 1 && !mpeg1 ? 72 : 144) * bitrate / rate + pad;
        return (len, (version << 4) | (layer << 2) | rateIdx);
    }

    private static CarveHit? Mp3(CarveReader r)
    {
        if (r.Ascii(0, 3) != "ID3" || r[3] is < 2 or > 4) return null;
        int flags = r[5];
        long size = 0;
        for (int i = 6; i < 10; i++)
        {
            int b = r[i];
            if (b is < 0 or >= 0x80) return null; // syncsafe integer
            size = (size << 7) | (uint)b;
        }
        long pos = 10 + size + ((flags & 0x10) != 0 ? 10 : 0);
        long max = Math.Min(r.Limit, MaxMedia);
        // tolerate zero padding written after the declared tag size
        for (int skipped = 0; r[pos] == 0 && skipped < 64 * 1024; skipped++) pos++;

        var (first, key) = Mp3Frame(r, pos);
        if (first == 0) return null;
        int frames = 0;
        while (pos + 4 <= max)
        {
            var (len, k) = Mp3Frame(r, pos);
            if (len == 0 || k != key || pos + len > max) break;
            pos += len;
            frames++;
        }
        if (frames < 8) return null;
        if (r.Ascii(pos, 3) == "TAG" && pos + 128 <= max) pos += 128; // ID3v1
        return new CarveHit("mp3", "MP3 audio", pos);
    }

    // ------------------------------------------------------------------ RAR

    private static (long Value, int Len) RarVint(CarveReader r, long pos)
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

    private static CarveHit? Rar(CarveReader r)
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
            var (headerSize, hl) = RarVint(r, pos + 4);
            if (headerSize is <= 0 or > 2 * 1024 * 1024) return null;
            if (Crc32(r, pos + 4, hl + headerSize) != crc) return null;
            long p = pos + 4 + hl;
            var (type, tl) = RarVint(r, p); p += tl;
            var (flags, fl) = RarVint(r, p); p += fl;
            if (type is < 1 or > 5 || flags < 0) return null;
            if ((flags & 1) != 0) { var (_, el) = RarVint(r, p); p += el; }
            long data = 0;
            if ((flags & 2) != 0) { (data, int dl) = RarVint(r, p); if (data < 0) return null; }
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
            if (type is 0x73 or 0x74 && (Crc32(r, pos + 2, size - 2) & 0xFFFF) != r.U16LE(pos))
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

    // ------------------------------------------------------------------ SQLite

    private static CarveHit? Sqlite(CarveReader r)
    {
        if (r.Ascii(0, 16) != "SQLite format 3\0") return null;
        int pageSize = r.U16BE(16);
        if (pageSize == 1) pageSize = 65536;
        if (pageSize < 512 || (pageSize & (pageSize - 1)) != 0) return null;
        long pages = r.U32BE(28);
        // the page count in the header is valid only when written by the same version as the last change
        if (pages <= 0 || r.U32BE(92) != r.U32BE(24)) return null;
        long total = pages * pageSize;
        return total <= Math.Min(r.Limit, MaxDocument) ? new CarveHit("sqlite", "SQLite database", total) : null;
    }

    // ------------------------------------------------------------------ Photoshop

    private static CarveHit? Psd(CarveReader r)
    {
        if (r.Ascii(0, 4) != "8BPS") return null;
        int version = r.U16BE(4);
        if (version is not (1 or 2)) return null;
        int channels = r.U16BE(12), depth = r.U16BE(22);
        long height = r.U32BE(14), width = r.U32BE(18);
        long maxDim = version == 1 ? 30000 : 300000;
        if (channels is < 1 or > 56 || depth is not (1 or 8 or 16 or 32) || height is < 1 || width is < 1 || height > maxDim || width > maxDim)
            return null;
        long max = Math.Min(r.Limit, MaxDocument);
        long pos = 26;
        long colorMode = r.U32BE(pos); if (colorMode < 0) return null; pos += 4 + colorMode;
        long resources = r.U32BE(pos); if (resources < 0) return null; pos += 4 + resources;
        long layers = version == 1 ? r.U32BE(pos) : r.U64BE(pos); if (layers < 0) return null; pos += (version == 1 ? 4 : 8) + layers;
        if (pos + 2 > max) return null;
        int compression = r.U16BE(pos);
        pos += 2;
        long rows = height * channels;
        if (compression == 0)
            pos += (width * depth + 7) / 8 * rows;
        else if (compression == 1)
        {
            int entry = version == 1 ? 2 : 4;
            long table = pos, sum = 0;
            for (long i = 0; i < rows; i++)
            {
                long n = entry == 2 ? r.U16BE(table + i * 2) : r.U32BE(table + i * 4);
                if (n < 0) return null;
                sum += n;
            }
            pos += rows * entry + sum;
        }
        else return null; // ZIP-compressed image data has no stored length
        return pos <= max ? new CarveHit(version == 1 ? "psd" : "psb", "Photoshop image", pos) : null;
    }

    // ------------------------------------------------------------------ TIFF and TIFF-based RAW (CR2, NEF, ARW, DNG, PEF)

    private static readonly int[] TiffTypeSize = { 0, 1, 1, 2, 4, 8, 1, 1, 2, 4, 8, 4, 8, 4 };

    private static CarveHit? Tiff(CarveReader r)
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
                long bytes = n * TiffTypeSize[type];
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
