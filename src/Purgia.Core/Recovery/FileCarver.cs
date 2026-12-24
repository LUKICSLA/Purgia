using System.Buffers.Binary;
using System.Text;

namespace Purgia.Core.Recovery;

/// <summary>File found by content (deep scan)</summary>
public readonly record struct CarveHit(string Extension, string Kind, long Length);

/// <summary>Random-access reader for carving, cached in 1 MB blocks</summary>
public sealed class CarveReader
{
    private const int BlockSize = 1 << 20;
    private readonly Func<long, int, byte[]> _readAbsolute;
    private readonly long _start;
    private byte[] _block = Array.Empty<byte>();
    private long _blockPos = -1;

    /// <param name="readAbsolute">Reads count bytes at an absolute offset</param>
    /// <param name="start">Candidate start</param>
    /// <param name="limit">Bytes available from start</param>
    public CarveReader(Func<long, int, byte[]> readAbsolute, long start, long limit)
    {
        _readAbsolute = readAbsolute;
        _start = start;
        Limit = Math.Max(0, limit);
    }

    /// <summary>Reader over an in-memory buffer (used by tests)</summary>
    public static CarveReader FromBytes(byte[] data, long start = 0) =>
        new((off, n) =>
        {
            if (off >= data.Length) return Array.Empty<byte>();
            var r = new byte[(int)Math.Min(n, data.Length - off)];
            Array.Copy(data, off, r, 0, r.Length);
            return r;
        }, start, data.Length - start);

    public long Limit { get; }

    private bool Load(long rel)
    {
        long blockRel = rel / BlockSize * BlockSize;
        if (blockRel == _blockPos) return true;
        int n = (int)Math.Min(BlockSize, Limit - blockRel);
        if (n <= 0) return false;
        _block = _readAbsolute(_start + blockRel, n);
        _blockPos = blockRel;
        return true;
    }

    /// <summary>Byte at a position, or -1 past the end</summary>
    public int this[long rel]
    {
        get
        {
            if (rel < 0 || rel >= Limit || !Load(rel)) return -1;
            int i = (int)(rel - _blockPos);
            return i < _block.Length ? _block[i] : -1;
        }
    }

    /// <summary>Fills <paramref name="dst"/>; false if the data ends</summary>
    public bool Read(long rel, Span<byte> dst)
    {
        int done = 0;
        while (done < dst.Length)
        {
            long p = rel + done;
            if (p < 0 || p >= Limit || !Load(p)) return false;
            int i = (int)(p - _blockPos);
            int n = Math.Min(dst.Length - done, _block.Length - i);
            if (n <= 0) return false;
            _block.AsSpan(i, n).CopyTo(dst[done..]);
            done += n;
        }
        return true;
    }

    public byte[] ReadBytes(long rel, int count)
    {
        var b = new byte[count];
        return Read(rel, b) ? b : Array.Empty<byte>();
    }

    public int U16LE(long rel) { Span<byte> b = stackalloc byte[2]; return Read(rel, b) ? BinaryPrimitives.ReadUInt16LittleEndian(b) : -1; }
    public int U16BE(long rel) { Span<byte> b = stackalloc byte[2]; return Read(rel, b) ? BinaryPrimitives.ReadUInt16BigEndian(b) : -1; }
    public long U32LE(long rel) { Span<byte> b = stackalloc byte[4]; return Read(rel, b) ? BinaryPrimitives.ReadUInt32LittleEndian(b) : -1; }
    public long U32BE(long rel) { Span<byte> b = stackalloc byte[4]; return Read(rel, b) ? BinaryPrimitives.ReadUInt32BigEndian(b) : -1; }
    public long U64LE(long rel) { Span<byte> b = stackalloc byte[8]; return Read(rel, b) ? (long)BinaryPrimitives.ReadUInt64LittleEndian(b) : -1; }
    public long U64BE(long rel) { Span<byte> b = stackalloc byte[8]; return Read(rel, b) ? (long)BinaryPrimitives.ReadUInt64BigEndian(b) : -1; }

    public string Ascii(long rel, int count)
    {
        var b = ReadBytes(rel, count);
        return b.Length == count ? Encoding.ASCII.GetString(b) : "";
    }

    /// <summary>First <paramref name="pattern"/> in [from, to), or -1</summary>
    public long IndexOf(ReadOnlySpan<byte> pattern, long from, long to)
    {
        to = Math.Min(to, Limit);
        long pos = Math.Max(0, from);
        while (pos < to)
        {
            if (!Load(pos)) return -1;
            int i = (int)(pos - _blockPos);
            // overlap so a pattern across blocks is found
            int avail = (int)Math.Min(_block.Length - i, to - pos);
            if (avail <= 0) return -1;
            int idx = _block.AsSpan(i, avail).IndexOf(pattern);
            if (idx >= 0 && idx + pattern.Length <= avail) return pos + idx;
            long next = pos + avail;
            // boundary: check the overlapping window
            if (next < to)
            {
                long ov = Math.Max(pos, next - pattern.Length + 1);
                var tmp = ReadBytes(ov, (int)Math.Min(pattern.Length * 2 - 2, to - ov));
                int j = tmp.AsSpan().IndexOf(pattern);
                if (j >= 0) return ov + j;
            }
            pos = next;
        }
        return -1;
    }
}

/// <summary>File carving: header + exact length from the structure (few false positives)</summary>
public static partial class CarveFormats
{
    public const long MaxImage = 256L << 20;
    public const long MaxDocument = 1L << 30;
    public const long MaxMedia = 4L << 30;

    /// <summary>Supported formats (shown in the UI)</summary>
    public static readonly string[] SupportedNames =
    {
        "JPEG", "PNG", "GIF", "BMP", "PDF", "ZIP / DOCX / XLSX / PPTX / ODT / EPUB", "DOC / XLS / PPT / MSG",
        "WAV / AVI / WEBP", "MP4 / MOV / M4A / HEIC / 3GP", "MKV / WebM", "7Z", "RAR", "MP3",
        "TIFF / CR2 / NEF / ARW / DNG / PEF", "PSD / PSB", "SQLite",
    };

    /// <summary>Fast header test - the first bytes of a cluster</summary>
    public static bool LooksLikeHeader(ReadOnlySpan<byte> b)
    {
        if (b.Length < 16) return false;
        return (b[0] == 0xFF && b[1] == 0xD8 && b[2] == 0xFF)
            || (b[0] == 0x89 && b[1] == 'P' && b[2] == 'N' && b[3] == 'G')
            || (b[0] == 'G' && b[1] == 'I' && b[2] == 'F' && b[3] == '8')
            || (b[0] == 'B' && b[1] == 'M' && b[6] == 0 && b[7] == 0 && b[8] == 0 && b[9] == 0)
            || (b[0] == '%' && b[1] == 'P' && b[2] == 'D' && b[3] == 'F')
            || (b[0] == 'P' && b[1] == 'K' && b[2] == 3 && b[3] == 4)
            || (b[0] == 0xD0 && b[1] == 0xCF && b[2] == 0x11 && b[3] == 0xE0)
            || (b[0] == 'R' && b[1] == 'I' && b[2] == 'F' && b[3] == 'F')
            || (b[4] == 'f' && b[5] == 't' && b[6] == 'y' && b[7] == 'p')
            || (b[0] == 0x1A && b[1] == 0x45 && b[2] == 0xDF && b[3] == 0xA3)
            || (b[0] == '7' && b[1] == 'z' && b[2] == 0xBC && b[3] == 0xAF)
            || (b[0] == 'R' && b[1] == 'a' && b[2] == 'r' && b[3] == '!' && b[4] == 0x1A)
            || (b[0] == 'I' && b[1] == 'D' && b[2] == '3' && b[3] is >= 2 and <= 4)
            || (b[0] == 'I' && b[1] == 'I' && b[2] == 42 && b[3] == 0)
            || (b[0] == 'M' && b[1] == 'M' && b[2] == 0 && b[3] == 42)
            || (b[0] == '8' && b[1] == 'B' && b[2] == 'P' && b[3] == 'S')
            || (b[0] == 'S' && b[1] == 'Q' && b[2] == 'L' && b[3] == 'i' && b[4] == 't' && b[5] == 'e');
    }

    /// <summary>Parser family of an extension, null if not verifiable</summary>
    public static string? Family(string ext) => ext.ToLowerInvariant() switch
    {
        "jpg" or "jpeg" or "jpe" or "jfif" => "jpeg",
        "png" => "png",
        "gif" => "gif",
        "bmp" or "dib" => "bmp",
        "pdf" => "pdf",
        "zip" or "docx" or "xlsx" or "pptx" or "docm" or "xlsm" or "pptm" or "odt" or "ods" or "odp" or "epub" or "jar" or "apk" or "vsdx" => "zip",
        "doc" or "xls" or "ppt" or "msg" or "vsd" or "pub" => "ole",
        "wav" or "avi" or "webp" => "riff",
        "mp4" or "m4v" or "mov" or "m4a" or "m4b" or "3gp" or "3g2" or "heic" or "heif" or "avif" => "iso",
        "mkv" or "webm" or "mka" => "mkv",
        "7z" => "7z",
        "rar" => "rar",
        "mp3" => "mp3",
        "tif" or "tiff" or "cr2" or "nef" or "nrw" or "arw" or "dng" or "pef" => "tiff",
        "psd" or "psb" => "psd",
        "sqlite" or "sqlite3" or "db3" => "sqlite",
        _ => null,
    };

    public static bool CanVerify(string ext) => Family(ext) is not null;

    public static bool SameFamily(string a, string b) => Family(a) is { } fa && fa == Family(b);

    /// <summary>Checks the content has a complete structure of type <paramref name="ext"/></summary>
    public static IntegrityState Verify(CarveReader r, string ext, long size)
    {
        var family = Family(ext);
        if (family is null) return IntegrityState.Unknown;
        long max = family switch { "jpeg" or "png" or "gif" or "bmp" => MaxImage, "riff" or "iso" or "mkv" or "mp3" or "rar" => MaxMedia, _ => MaxDocument };
        if (size > max) return IntegrityState.Unknown;
        var hit = TryCarve(r);
        if (hit is not { } h || Family(h.Extension) != family || h.Length > size) return IntegrityState.Damaged;
        return IntegrityState.Valid;
    }

    public static CarveHit? TryCarve(CarveReader r) => Recognize(r) is { Length: > 0 } hit ? hit : null; // a damaged header can claim any length

    private static CarveHit? Recognize(CarveReader r)
    {
        try
        {
            int b0 = r[0], b1 = r[1], b2 = r[2], b3 = r[3];
            if (b0 == 0xFF && b1 == 0xD8 && b2 == 0xFF) return Jpeg(r);
            if (b0 == 0x89 && b1 == 'P') return Png(r);
            if (b0 == 'G' && b1 == 'I') return Gif(r);
            if (b0 == 'B' && b1 == 'M') return Bmp(r);
            if (b0 == '%' && b1 == 'P') return Pdf(r);
            if (b0 == 'P' && b1 == 'K' && b2 == 3 && b3 == 4) return Zip(r);
            if (b0 == 0xD0 && b1 == 0xCF) return Ole(r);
            if (b0 == 'R' && b1 == 'I' && b2 == 'F' && b3 == 'F') return Riff(r);
            if (r.Ascii(4, 4) == "ftyp") return IsoMedia(r);
            if (b0 == 0x1A && b1 == 0x45) return Matroska(r);
            if (b0 == '7' && b1 == 'z') return SevenZip(r);
            if (b0 == 'R' && b1 == 'a') return Rar(r);
            if (b0 == 'I' && b1 == 'D') return Mp3(r);
            if ((b0 == 'I' && b1 == 'I') || (b0 == 'M' && b1 == 'M')) return Tiff(r);
            if (b0 == '8' && b1 == 'B') return Psd(r);
            if (b0 == 'S' && b1 == 'Q') return Sqlite(r);
        }
        catch (Exception)
        {
            // corrupted structure = no hit
        }
        return null;
    }

    // ------------------------------------------------------------------ JPEG

    private static readonly byte[] Ff = { 0xFF };

    private static CarveHit? Jpeg(CarveReader r)
    {
        int m0 = r[3];
        bool okStart = m0 is >= 0xE0 and <= 0xEF or 0xDB or 0xC0 or 0xC2 or 0xC4 or 0xFE;
        if (!okStart) return null;
        long pos = 2, max = Math.Min(r.Limit, MaxImage);
        bool sawScan = false, sawFrame = false;
        int segments = 0;
        while (pos + 2 <= max && segments++ < 100_000)
        {
            if (r[pos] != 0xFF) return null;
            int m = r[pos + 1];
            while (m == 0xFF) { pos++; m = r[pos + 1]; }
            if (m < 0) return null;
            if (m == 0xD9) return sawScan && sawFrame ? new CarveHit("jpg", "JPEG image", pos + 2) : null;
            if (m is >= 0xD0 and <= 0xD7 or 0x01) { pos += 2; continue; }
            int len = r.U16BE(pos + 2);
            if (len < 2) return null;
            if (m is >= 0xC0 and <= 0xCF and not 0xC4 and not 0xC8 and not 0xCC) sawFrame = true;
            pos += 2 + len;
            if (m != 0xDA) continue;

            // entropy-coded data until a marker other than FF00 / RSTn
            sawScan = true;
            while (pos < max)
            {
                long ff = r.IndexOf(Ff, pos, max);
                if (ff < 0) return null;
                int n = r[ff + 1];
                if (n == 0x00 || n is >= 0xD0 and <= 0xD7 || n == 0xFF) { pos = ff + (n == 0xFF ? 1 : 2); continue; }
                pos = ff;
                break;
            }
        }
        return null;
    }

    // ------------------------------------------------------------------ PNG

    private static CarveHit? Png(CarveReader r)
    {
        if (r.U64BE(0) != unchecked((long)0x89504E470D0A1A0AUL)) return null;
        long pos = 8, max = Math.Min(r.Limit, MaxImage);
        bool first = true;
        while (pos + 12 <= max)
        {
            long len = r.U32BE(pos);
            var type = r.Ascii(pos + 4, 4);
            if (len < 0 || len > int.MaxValue || type.Length != 4 || !type.All(char.IsAsciiLetter)) return null;
            if (first && type != "IHDR") return null;
            first = false;
            // chunk CRC mismatch = foreign or damaged data
            if (Crc32(r, pos + 4, 4 + len) != r.U32BE(pos + 8 + len)) return null;
            pos += 12 + len;
            if (type == "IEND") return pos <= max ? new CarveHit("png", "PNG image", pos) : null;
        }
        return null;
    }

    private static readonly uint[] CrcTable = Enumerable.Range(0, 256).Select(n =>
    {
        uint c = (uint)n;
        for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
        return c;
    }).ToArray();

    /// <summary>CRC-32 of a range, or -1 if the data ends</summary>
    internal static long Crc32(CarveReader r, long pos, long length)
    {
        uint crc = 0xFFFFFFFF;
        var buf = new byte[64 * 1024];
        for (long done = 0; done < length;)
        {
            int n = (int)Math.Min(buf.Length, length - done);
            if (!r.Read(pos + done, buf.AsSpan(0, n))) return -1;
            for (int i = 0; i < n; i++) crc = CrcTable[(crc ^ buf[i]) & 0xFF] ^ (crc >> 8);
            done += n;
        }
        return crc ^ 0xFFFFFFFF;
    }

    // ------------------------------------------------------------------ GIF

    private static CarveHit? Gif(CarveReader r)
    {
        var sig = r.Ascii(0, 6);
        if (sig != "GIF87a" && sig != "GIF89a") return null;
        long max = Math.Min(r.Limit, MaxImage);
        int flags = r[10];
        long pos = 13 + ((flags & 0x80) != 0 ? 3 * (1 << ((flags & 7) + 1)) : 0);
        bool image = false;
        while (pos < max)
        {
            int b = r[pos];
            if (b == 0x3B) return image ? new CarveHit("gif", "GIF image", pos + 1) : null;
            if (b == 0x21) { pos += 2; }
            else if (b == 0x2C)
            {
                int lf = r[pos + 9];
                pos += 10 + ((lf & 0x80) != 0 ? 3 * (1 << ((lf & 7) + 1)) : 0) + 1;
                image = true;
            }
            else return null;
            // sub-blocks
            while (pos < max)
            {
                int n = r[pos];
                if (n < 0) return null;
                pos += 1 + n;
                if (n == 0) break;
            }
        }
        return null;
    }

    // ------------------------------------------------------------------ BMP

    private static CarveHit? Bmp(CarveReader r)
    {
        long size = r.U32LE(2), dataOffset = r.U32LE(10), dib = r.U32LE(14);
        if (size < 30 || size > MaxImage || r.U32LE(6) != 0) return null;
        if (dataOffset < 26 || dataOffset >= size) return null;
        if (dib is not (12 or 40 or 52 or 56 or 64 or 108 or 124)) return null;
        if (dib >= 40)
        {
            long w = r.U32LE(18);
            int planes = r.U16LE(26), bpp = r.U16LE(28);
            if (w <= 0 || w > 100_000 || planes != 1 || bpp is not (1 or 4 or 8 or 16 or 24 or 32)) return null;
        }
        return size <= r.Limit ? new CarveHit("bmp", "BMP image", size) : null;
    }

    // ------------------------------------------------------------------ PDF

    private static CarveHit? Pdf(CarveReader r)
    {
        var head = r.Ascii(0, 8);
        if (!head.StartsWith("%PDF-") || !char.IsAsciiDigit(head[5])) return null;
        long max = Math.Min(r.Limit, MaxDocument);
        var eof = "%%EOF"u8.ToArray();
        var pdf = "%PDF-"u8.ToArray();
        long e = r.IndexOf(eof, 8, max);
        if (e < 0) return null;
        long end = e + 5;
        // follow incremental-update %%EOF markers
        while (true)
        {
            long window = Math.Min(max, end + (1 << 20));
            long next = r.IndexOf(eof, end, window);
            if (next < 0) break;
            long other = r.IndexOf(pdf, end, next);
            if (other >= 0) break;
            end = next + 5;
        }
        for (int i = 0; i < 2 && (r[end] == '\r' || r[end] == '\n'); i++) end++;
        return new CarveHit("pdf", "PDF document", end);
    }

    // ------------------------------------------------------------------ ZIP and Office Open XML

    private static CarveHit? Zip(CarveReader r)
    {
        int nameLen = r.U16LE(26);
        if (nameLen is <= 0 or > 1024 || r.U16LE(4) > 63) return null;
        long max = Math.Min(r.Limit, MaxDocument);
        var eocdSig = new byte[] { 0x50, 0x4B, 0x05, 0x06 };
        long pos = 30;
        for (int tries = 0; tries < 16; tries++)
        {
            long e = r.IndexOf(eocdSig, pos, max);
            if (e < 0) return null;
            long cdSize = r.U32LE(e + 12), cdOffset = r.U32LE(e + 16);
            int comment = r.U16LE(e + 20);
            if (cdSize >= 0 && cdOffset >= 0 && comment >= 0 && cdOffset + cdSize == e)
            {
                long length = e + 22 + comment;
                var (ext, kind) = ZipKind(r, cdOffset, cdSize);
                return new CarveHit(ext, kind, length);
            }
            pos = e + 4;
        }
        return null;
    }

    private static (string Ext, string Kind) ZipKind(CarveReader r, long cdOffset, long cdSize)
    {
        // OpenDocument / EPUB: the first entry is an uncompressed "mimetype"
        if (r.Ascii(30, 8) == "mimetype")
        {
            var mime = r.Ascii(30 + 8 + r.U16LE(28), 80);
            if (mime.Contains("opendocument.text")) return ("odt", "OpenDocument text");
            if (mime.Contains("opendocument.spreadsheet")) return ("ods", "OpenDocument spreadsheet");
            if (mime.Contains("opendocument.presentation")) return ("odp", "OpenDocument presentation");
            if (mime.Contains("epub")) return ("epub", "EPUB e-book");
        }
        var cd = Encoding.ASCII.GetString(r.ReadBytes(cdOffset, (int)Math.Min(cdSize, 4 << 20)));
        if (cd.Contains("word/")) return ("docx", "Word document");
        if (cd.Contains("xl/")) return ("xlsx", "Excel workbook");
        if (cd.Contains("ppt/")) return ("pptx", "PowerPoint presentation");
        if (cd.Contains("AndroidManifest.xml")) return ("apk", "Android package");
        if (cd.Contains("META-INF/MANIFEST.MF")) return ("jar", "Java archive");
        return ("zip", "ZIP archive");
    }

    // ------------------------------------------------------------------ legacy Office (OLE2 compound file)

    private static CarveHit? Ole(CarveReader r)
    {
        if (r.U64LE(0) != unchecked((long)0xE11AB1A1E011CFD0UL)) return null;
        int shift = r.U16LE(0x1E);
        if (shift is not (9 or 12)) return null;
        int sector = 1 << shift;
        long fatSectors = r.U32LE(0x2C);
        if (fatSectors is <= 0 or > 109) return null; // larger files need DIFAT chains - not carved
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

    // ------------------------------------------------------------------ RIFF

    private static CarveHit? Riff(CarveReader r)
    {
        long size = r.U32LE(4) + 8;
        var form = r.Ascii(8, 4);
        var chunk = r.Ascii(12, 4);
        if (size < 20 || size > Math.Min(r.Limit, MaxMedia) || chunk.Length != 4 || !chunk.All(c => c is >= ' ' and <= '~')) return null;
        return form switch
        {
            "WAVE" => new CarveHit("wav", "WAV audio", size),
            "AVI " => new CarveHit("avi", "AVI video", size),
            "WEBP" => new CarveHit("webp", "WebP image", size),
            _ => null,
        };
    }

    // ------------------------------------------------------------------ ISO base media (MP4, MOV, HEIC...)

    private static readonly HashSet<string> TopLevelBoxes = new()
    {
        "ftyp", "moov", "mdat", "free", "skip", "wide", "uuid", "meta", "pdin", "moof", "mfra", "styp", "sidx", "pnot", "udta", "junk",
    };

    private static CarveHit? IsoMedia(CarveReader r)
    {
        long ftyp = r.U32BE(0);
        if (ftyp is < 16 or > 512 || ftyp % 4 != 0) return null;
        var brand = r.Ascii(8, 4);
        long max = Math.Min(r.Limit, MaxMedia);
        long pos = 0;
        bool moov = false, mdat = false, meta = false;
        while (pos + 8 <= max)
        {
            long size = r.U32BE(pos);
            var type = r.Ascii(pos + 4, 4);
            if (!TopLevelBoxes.Contains(type)) break;
            if (size == 1) size = r.U64BE(pos + 8);
            else if (size == 0) return null; // box "to the end of file" - the length is unknown
            if (size < 8 || pos + size > max) break;
            moov |= type == "moov";
            mdat |= type == "mdat";
            meta |= type == "meta";
            pos += size;
        }
        bool heif = brand is "heic" or "heix" or "mif1" or "msf1" or "hevc" or "avif";
        if (!(mdat && (moov || (heif && meta)))) return null;
        return brand switch
        {
            "qt  " => new CarveHit("mov", "QuickTime video", pos),
            "M4A " or "M4B " => new CarveHit("m4a", "M4A audio", pos),
            "avif" => new CarveHit("avif", "AVIF image", pos),
            _ when heif => new CarveHit("heic", "HEIC image", pos),
            _ when brand.StartsWith("3g") => new CarveHit("3gp", "3GP video", pos),
            _ => new CarveHit("mp4", "MP4 video", pos),
        };
    }

    // ------------------------------------------------------------------ Matroska / WebM

    private static (long Value, int Len) Vint(CarveReader r, long pos, bool keepMarker)
    {
        int first = r[pos];
        if (first <= 0) return (-1, 0);
        int len = 1;
        while (len <= 8 && (first & (0x80 >> (len - 1))) == 0) len++;
        if (len > 8) return (-1, 0);
        long v = keepMarker ? first : first & (0xFF >> len);
        bool allOnes = (first & (0xFF >> len)) == (0xFF >> len);
        for (int i = 1; i < len; i++)
        {
            int b = r[pos + i];
            if (b < 0) return (-1, 0);
            allOnes &= b == 0xFF;
            v = (v << 8) | (uint)b;
        }
        if (!keepMarker && allOnes) return (long.MaxValue, len); // unknown size
        return (v, len);
    }

    private static CarveHit? Matroska(CarveReader r)
    {
        if (r.U32BE(0) != 0x1A45DFA3) return null;
        var (hsize, hl) = Vint(r, 4, false);
        if (hsize is <= 0 or > 4096) return null;
        long pos = 4 + hl + hsize;
        var header = Encoding.ASCII.GetString(r.ReadBytes(4 + hl, (int)hsize));
        var (id, il) = Vint(r, pos, true);
        if (id != 0x18538067) return null; // Segment
        var (size, sl) = Vint(r, pos + il, false);
        if (size <= 0 || size == long.MaxValue) return null;
        long total = pos + il + sl + size;
        if (total > Math.Min(r.Limit, MaxMedia)) return null;
        return header.Contains("webm")
            ? new CarveHit("webm", "WebM video", total)
            : new CarveHit("mkv", "Matroska video", total);
    }

    // ------------------------------------------------------------------ 7-Zip

    private static CarveHit? SevenZip(CarveReader r)
    {
        var sig = r.ReadBytes(0, 6);
        if (sig.Length != 6 || sig[2] != 0xBC || sig[3] != 0xAF || sig[4] != 0x27 || sig[5] != 0x1C) return null;
        long nextOffset = r.U64LE(12), nextSize = r.U64LE(20);
        if (nextOffset is < 0 or > MaxDocument || nextSize is <= 0 or > 1 << 30) return null;
        long total = 32 + nextOffset + nextSize;
        return total <= Math.Min(r.Limit, MaxDocument) ? new CarveHit("7z", "7-Zip archive", total) : null;
    }
}
