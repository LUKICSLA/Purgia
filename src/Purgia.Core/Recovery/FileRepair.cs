using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using Purgia.Core.Util;

namespace Purgia.Core.Recovery;

public sealed record RepairResult(byte[] Data, string Message);

public sealed record RepairedFile(string Path, string Message);

/// <summary>Salvages damaged photos and documents: cut-off JPEG/PNG get a proper end, ZIP-based documents are rebuilt from their intact entries</summary>
public static class FileRepair
{
    private static readonly string[] Extensions =
    {
        "jpg", "jpeg", "jpe", "jfif", "png", "zip", "docx", "xlsx", "pptx", "docm", "xlsm", "pptm", "odt", "ods", "odp", "epub", "vsdx",
    };

    public static bool CanRepair(string extension) => Extensions.Contains(extension.TrimStart('.').ToLowerInvariant());

    /// <summary>Repaired content, or null when the data is complete or cannot be saved</summary>
    public static RepairResult? Repair(byte[] d)
    {
        if (d.Length < 8) return null;
        if (d[0] == 0xFF && d[1] == 0xD8 && d[2] == 0xFF) return Jpeg(d);
        if (d[0] == 0x89 && d[1] == 'P' && d[2] == 'N' && d[3] == 'G') return Png(d);
        if (d[0] == 'P' && d[1] == 'K' && d[2] == 3 && d[3] == 4) return Zip(d);
        return null;
    }

    /// <summary>Writes "name (repaired).ext" next to the file; null when nothing needed or could be repaired</summary>
    public static RepairedFile? TryRepairFile(string path)
    {
        var info = new FileInfo(path);
        if (!info.Exists || info.Length > 1L << 30) return null;
        var result = Repair(File.ReadAllBytes(path));
        if (result is null) return null;
        var dir = info.DirectoryName!;
        var name = Path.GetFileNameWithoutExtension(path);
        var target = Path.Combine(dir, $"{name} (repaired){info.Extension}");
        for (int i = 2; File.Exists(target); i++) target = Path.Combine(dir, $"{name} (repaired {i}){info.Extension}");
        File.WriteAllBytes(target, result.Data);
        try { File.SetLastWriteTimeUtc(target, info.LastWriteTimeUtc); } catch { }
        Log.Write($"REPAIR {path} -> {target}: {result.Message}");
        return new RepairedFile(target, result.Message);
    }

    // ------------------------------------------------------------------ JPEG

    private static bool IsJpegMarker(int m) =>
        m is >= 0xC0 and <= 0xCF or 0xDA or 0xDB or 0xDC or 0xDD or 0xDE or 0xDF or >= 0xE0 and <= 0xEF or 0xFE or 0xD9;

    private static RepairResult? Jpeg(byte[] d)
    {
        int n = d.Length, pos = 2, cut = -1, scanStart = -1;
        bool frame = false;
        while (pos + 2 <= n)
        {
            if (d[pos] != 0xFF) { cut = scanStart > 0 ? pos : -1; break; }
            int m = d[pos + 1];
            while (m == 0xFF && pos + 2 < n) { pos++; m = d[pos + 1]; }
            if (m == 0xD9) return null; // complete
            if (m is >= 0xD0 and <= 0xD7 or 0x01) { pos += 2; continue; }
            if (!IsJpegMarker(m) || pos + 4 > n) { cut = scanStart > 0 ? pos : -1; break; }
            int len = BinaryPrimitives.ReadUInt16BigEndian(d.AsSpan(pos + 2));
            if (len < 2 || pos + 2 + len > n) { cut = scanStart > 0 ? pos : -1; break; }
            if (m is >= 0xC0 and <= 0xCF and not 0xC4 and not 0xC8 and not 0xCC) frame = true;
            pos += 2 + len;
            if (m != 0xDA) continue;

            if (scanStart < 0) scanStart = pos;
            // entropy-coded data up to the next real marker
            int i = pos;
            while (true)
            {
                i = Array.IndexOf(d, (byte)0xFF, i);
                if (i < 0 || i + 1 >= n) { cut = n; break; }
                int next = d[i + 1];
                if (next == 0x00 || next is >= 0xD0 and <= 0xD7) { i += 2; continue; }
                if (next == 0xFF) { i++; continue; }
                break;
            }
            if (cut >= 0) break;
            pos = i;
        }
        if (cut < 0 && scanStart > 0) cut = Math.Min(pos, n);
        if (!frame || scanStart < 0 || cut < scanStart + 16) return null;
        // a zeroed tail is overwritten space, not image data
        int end = cut;
        while (end > scanStart && d[end - 1] == 0) end--;
        if (cut - end < 512) end = cut;
        var output = new byte[end + 2];
        Array.Copy(d, output, end);
        output[end] = 0xFF;
        output[end + 1] = 0xD9;
        return new RepairResult(output, "JPEG was cut off - the picture is restored up to the damaged part, the rest stays grey");
    }

    // ------------------------------------------------------------------ PNG

    private static readonly uint[] CrcTable = Enumerable.Range(0, 256).Select(i =>
    {
        uint c = (uint)i;
        for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
        return c;
    }).ToArray();

    internal static uint Crc32(ReadOnlySpan<byte> data)
    {
        uint c = 0xFFFFFFFF;
        foreach (var b in data) c = CrcTable[(c ^ b) & 0xFF] ^ (c >> 8);
        return c ^ 0xFFFFFFFF;
    }

    private static RepairResult? Png(byte[] d)
    {
        if (BinaryPrimitives.ReadUInt64BigEndian(d) != 0x89504E470D0A1A0AUL) return null;
        int pos = 8, idatCount = 0;
        var before = new List<(string Type, byte[] Data)>(); // chunks before the image data (IHDR, PLTE, tRNS...)
        var idat = new MemoryStream();
        while (pos + 12 <= d.Length)
        {
            long len = BinaryPrimitives.ReadUInt32BigEndian(d.AsSpan(pos));
            var type = Encoding.ASCII.GetString(d, pos + 4, 4);
            if (len > int.MaxValue || pos + 12 + len > d.Length)
            {
                // the cut went through an image data block - keep what is there
                if (type == "IDAT" && idatCount + before.Count > 0) { idat.Write(d.AsSpan(pos + 8)); idatCount++; }
                break;
            }
            uint crc = BinaryPrimitives.ReadUInt32BigEndian(d.AsSpan(pos + 8 + (int)len));
            if (!type.All(char.IsAsciiLetter) || Crc32(d.AsSpan(pos + 4, 4 + (int)len)) != crc) break;
            if (type == "IEND") return null; // complete
            var data = d.AsSpan(pos + 8, (int)len).ToArray();
            if (type == "IDAT") { idat.Write(data); idatCount++; }
            else if (idatCount == 0) before.Add((type, data));
            pos += 12 + (int)len;
        }
        if (before.Count == 0 || before[0].Type != "IHDR" || before[0].Data.Length < 13 || idatCount == 0) return null;

        var h = before[0].Data;
        long width = BinaryPrimitives.ReadUInt32BigEndian(h), height = BinaryPrimitives.ReadUInt32BigEndian(h.AsSpan(4));
        int depth = h[8], colorType = h[9], interlace = h[12];
        int channels = colorType switch { 0 => 1, 2 => 3, 3 => 1, 4 => 2, 6 => 4, _ => 0 };
        long stride = (width * channels * depth + 7) / 8 + 1;
        if (channels == 0 || interlace != 0 || width is < 1 or > 65535 || height is < 1 or > 65535 || stride * height > 1L << 30) return null;

        // decompress what survived, pad the missing rows, compress again into one valid stream
        var raw = new byte[stride * height];
        int got = 0;
        try
        {
            idat.Position = 0;
            using var z = new ZLibStream(idat, CompressionMode.Decompress);
            int r;
            while (got < raw.Length && (r = z.Read(raw, got, Math.Min(16384, raw.Length - got))) > 0) got += r; // small reads keep the data before a break
        }
        catch (InvalidDataException) { }
        long rows = got / stride;
        if (rows == 0) return null;
        Array.Clear(raw, (int)(rows * stride), raw.Length - (int)(rows * stride)); // filter 0, zero pixels

        using var packed = new MemoryStream();
        using (var z = new ZLibStream(packed, CompressionLevel.Optimal, true)) z.Write(raw);
        using var output = new MemoryStream();
        output.Write(d.AsSpan(0, 8));
        void Chunk(string type, ReadOnlySpan<byte> data)
        {
            Span<byte> len = stackalloc byte[4];
            BinaryPrimitives.WriteUInt32BigEndian(len, (uint)data.Length);
            output.Write(len);
            var body = new byte[4 + data.Length];
            Encoding.ASCII.GetBytes(type, body);
            data.CopyTo(body.AsSpan(4));
            output.Write(body);
            BinaryPrimitives.WriteUInt32BigEndian(len, Crc32(body));
            output.Write(len);
        }
        foreach (var (type, data) in before) Chunk(type, data);
        Chunk("IDAT", packed.ToArray());
        Chunk("IEND", ReadOnlySpan<byte>.Empty);
        return new RepairResult(output.ToArray(), rows >= height
            ? "PNG was missing its end - the complete picture is saved"
            : $"PNG was cut off - {rows:N0} of {height:N0} rows of the picture are restored, the rest is blank");
    }

    // ------------------------------------------------------------------ ZIP (DOCX, XLSX, PPTX, ODT, EPUB...)

    private sealed record ZipItem(string Name, byte[] Content, DateTime Modified);

    private static RepairResult? Zip(byte[] d)
    {
        var items = new List<ZipItem>();
        int found = 0, pos = 0;
        var sig = new byte[] { (byte)'P', (byte)'K', 3, 4 };
        while (pos + 30 <= d.Length)
        {
            int at = d.AsSpan(pos).IndexOf(sig);
            if (at < 0) break;
            pos += at;
            int flags = BinaryPrimitives.ReadUInt16LittleEndian(d.AsSpan(pos + 6));
            int method = BinaryPrimitives.ReadUInt16LittleEndian(d.AsSpan(pos + 8));
            int time = BinaryPrimitives.ReadUInt16LittleEndian(d.AsSpan(pos + 10)), date = BinaryPrimitives.ReadUInt16LittleEndian(d.AsSpan(pos + 12));
            uint crc = BinaryPrimitives.ReadUInt32LittleEndian(d.AsSpan(pos + 14));
            long csize = BinaryPrimitives.ReadUInt32LittleEndian(d.AsSpan(pos + 18));
            long usize = BinaryPrimitives.ReadUInt32LittleEndian(d.AsSpan(pos + 22));
            int nlen = BinaryPrimitives.ReadUInt16LittleEndian(d.AsSpan(pos + 26)), xlen = BinaryPrimitives.ReadUInt16LittleEndian(d.AsSpan(pos + 28));
            int dataStart = pos + 30 + nlen + xlen;
            if (nlen == 0 || dataStart > d.Length) { pos += 4; continue; }
            found++;
            string name = ((flags & 0x800) != 0 ? Encoding.UTF8 : Encoding.Latin1).GetString(d, pos + 30, nlen);
            int next = dataStart;
            if ((flags & 8) != 0)
            {
                // sizes follow the data in a descriptor
                int desc = d.AsSpan(dataStart).IndexOf(new byte[] { (byte)'P', (byte)'K', 7, 8 });
                if (desc < 0) { pos += 4; continue; }
                desc += dataStart;
                if (desc + 16 > d.Length) { pos += 4; continue; }
                crc = BinaryPrimitives.ReadUInt32LittleEndian(d.AsSpan(desc + 4));
                csize = desc - dataStart;
                usize = BinaryPrimitives.ReadUInt32LittleEndian(d.AsSpan(desc + 12));
                next = desc + 16;
            }
            else next = (int)Math.Min(d.Length, dataStart + csize);
            if (dataStart + csize > d.Length || usize > 512L << 20) { pos += 4; continue; }

            var content = Extract(d.AsSpan(dataStart, (int)csize), method, (int)usize);
            if (content is not null && Crc32(content) == crc && !name.EndsWith('/'))
                items.Add(new ZipItem(name, content, DosTime(date, time)));
            pos = Math.Max(next, pos + 4);
        }
        if (items.Count == 0 || found == 0) return null;
        bool hasDirectory = d.AsSpan().IndexOf(new byte[] { (byte)'P', (byte)'K', 5, 6 }) >= 0;
        if (items.Count == found && hasDirectory) return null; // nothing lost - the archive is fine

        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, true))
        {
            // OpenDocument / EPUB need "mimetype" first and uncompressed
            foreach (var it in items.OrderBy(i => i.Name == "mimetype" ? 0 : 1))
            {
                var e = zip.CreateEntry(it.Name, it.Name == "mimetype" ? CompressionLevel.NoCompression : CompressionLevel.Optimal);
                if (it.Modified > new DateTime(1980, 1, 2)) e.LastWriteTime = it.Modified;
                using var s = e.Open();
                s.Write(it.Content);
            }
        }
        return new RepairResult(ms.ToArray(), $"Document rebuilt from {items.Count} of {found} intact parts");
    }

    private static byte[]? Extract(ReadOnlySpan<byte> data, int method, int usize)
    {
        try
        {
            if (method == 0) return data.Length == usize ? data.ToArray() : null;
            if (method != 8) return null;
            using var input = new MemoryStream(data.ToArray());
            using var inflate = new DeflateStream(input, CompressionMode.Decompress);
            var output = new byte[usize];
            int got = inflate.ReadAtLeast(output, usize, false);
            return got == usize ? output : null;
        }
        catch (InvalidDataException) { return null; }
    }

    private static DateTime DosTime(int date, int time)
    {
        try { return new DateTime(1980 + (date >> 9), Math.Max(1, (date >> 5) & 15), Math.Max(1, date & 31), time >> 11, (time >> 5) & 63, Math.Min(59, (time & 31) * 2)); }
        catch { return DateTime.MinValue; }
    }
}
