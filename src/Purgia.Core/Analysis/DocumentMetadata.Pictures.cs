using System.IO.Compression;
using System.Text;
using Purgia.Core.IO;

namespace Purgia.Core.Analysis;

public static partial class DocumentMetadata
{
    private static void InspectJpeg(string path, DocMeta m)
    {
        var p = PhotoMetadata.Inspect(path);
        if (p is null) return;
        if (p.Latitude is { } la && p.Longitude is { } lo) Add(m, "Location (GPS)", FormattableString.Invariant($"{la:0.00000}, {lo:0.00000}"), true);
        else if (p.XmpLocation) Add(m, "Location (XMP)", "yes", true);
        Add(m, "Camera", p.Camera, false);
        if (p.Taken is { } t) Add(m, "Taken", t.ToString("yyyy-MM-dd HH:mm"), false);
        if (p.HasMetadata && m.Fields.Count == 0) Add(m, "Metadata", "EXIF, XMP or comments", false);
    }

    public static void InspectPng(byte[] d, DocMeta m)
    {
        foreach (var (type, start, length) in PngChunks(d))
        {
            if (type is "tEXt" or "zTXt" or "iTXt")
            {
                var (key, value) = PngText(type, d, start, length);
                bool personal = key.Equals("Author", StringComparison.OrdinalIgnoreCase) || key.Equals("Copyright", StringComparison.OrdinalIgnoreCase)
                    || key.Equals("Comment", StringComparison.OrdinalIgnoreCase) || key.Equals("Description", StringComparison.OrdinalIgnoreCase) || key.StartsWith("XML:", StringComparison.Ordinal);
                Add(m, key.StartsWith("XML:com.adobe.xmp", StringComparison.Ordinal) ? "XMP metadata" : key, key.StartsWith("XML:", StringComparison.Ordinal) ? "yes" : value, personal);
            }
            else if (type == "eXIf") Add(m, "EXIF data", "camera, date or location", true);
            else if (type == "tIME") Add(m, "Last modified", $"{BitConverter.ToUInt16(new[] { d[start + 1], d[start] })}-{d[start + 2]:00}-{d[start + 3]:00}", false);
        }
    }

    private static IEnumerable<(string Type, int Start, int Length)> PngChunks(byte[] d)
    {
        if (d.Length < 8 || d[0] != 0x89 || d[1] != 'P' || d[2] != 'N' || d[3] != 'G') yield break;
        int pos = 8;
        while (pos + 12 <= d.Length)
        {
            int len = (d[pos] << 24) | (d[pos + 1] << 16) | (d[pos + 2] << 8) | d[pos + 3];
            if (len < 0 || pos + 12 + len > d.Length) yield break;
            var type = Encoding.ASCII.GetString(d, pos + 4, 4);
            yield return (type, pos + 8, len);
            if (type == "IEND") yield break;
            pos += 12 + len;
        }
    }

    private static (string Key, string Value) PngText(string type, byte[] d, int start, int length)
    {
        int zero = Array.IndexOf(d, (byte)0, start, length);
        if (zero < 0) return ("Text", "");
        var key = Encoding.Latin1.GetString(d, start, zero - start);
        int rest = zero + 1, end = start + length;
        try
        {
            if (type == "tEXt") return (key, Encoding.Latin1.GetString(d, rest, end - rest));
            if (type == "zTXt") return (key, Encoding.Latin1.GetString(Inflate(d, rest + 1, end - rest - 1)));
            // iTXt: compression flag, method, language\0, translated keyword\0, text
            bool compressed = d[rest] == 1;
            int p = rest + 2;
            p = Array.IndexOf(d, (byte)0, p, end - p) + 1;
            p = Array.IndexOf(d, (byte)0, p, end - p) + 1;
            if (p <= 0) return (key, "");
            var bytes = compressed ? Inflate(d, p, end - p) : d.AsSpan(p, end - p).ToArray();
            return (key, Encoding.UTF8.GetString(bytes));
        }
        catch (InvalidDataException) { return (key, ""); }
    }

    private static byte[] Inflate(byte[] d, int start, int length)
    {
        using var z = new ZLibStream(new MemoryStream(d, start, length), CompressionMode.Decompress);
        return ReadLimited(z);
    }

    /// <summary>PNG without text, EXIF and time chunks; the picture data is copied unchanged</summary>
    public static byte[]? CleanPng(byte[] d)
    {
        var drop = PngChunks(d).Where(c => c.Type is "tEXt" or "zTXt" or "iTXt" or "eXIf" or "tIME").ToList();
        if (drop.Count == 0) return null;
        using var ms = new MemoryStream(d.Length);
        ms.Write(d, 0, 8);
        foreach (var (type, start, length) in PngChunks(d))
            if (!drop.Any(x => x.Start == start)) ms.Write(d, start - 8, length + 12);
        return ms.ToArray();
    }

    public static void InspectWebp(byte[] d, DocMeta m)
    {
        foreach (var (type, _, _) in RiffChunks(d))
        {
            if (type == "EXIF") Add(m, "EXIF data", "camera, date or location", true);
            else if (type == "XMP ") Add(m, "XMP metadata", "yes", true);
        }
    }

    private static IEnumerable<(string Type, int Start, int Length)> RiffChunks(byte[] d)
    {
        if (d.Length < 12 || Encoding.ASCII.GetString(d, 0, 4) != "RIFF" || Encoding.ASCII.GetString(d, 8, 4) != "WEBP") yield break;
        int pos = 12;
        while (pos + 8 <= d.Length)
        {
            var type = Encoding.ASCII.GetString(d, pos, 4);
            int len = BitConverter.ToInt32(d, pos + 4);
            if (len < 0 || pos + 8 + len > d.Length) yield break;
            yield return (type, pos + 8, len);
            pos += 8 + len + (len & 1);
        }
    }

    /// <summary>WebP without EXIF and XMP chunks (flags in VP8X and the RIFF size fixed)</summary>
    public static byte[]? CleanWebp(byte[] d)
    {
        var chunks = RiffChunks(d).ToList();
        if (!chunks.Any(c => c.Type is "EXIF" or "XMP ")) return null;
        using var ms = new MemoryStream(d.Length);
        ms.Write(d, 0, 12);
        foreach (var (type, start, length) in chunks)
        {
            if (type is "EXIF" or "XMP ") continue;
            int total = 8 + length + (length & 1);
            var copy = d.AsSpan(start - 8, Math.Min(total, d.Length - (start - 8))).ToArray();
            if (type == "VP8X" && copy.Length > 8) copy[8] &= unchecked((byte)~(0x08 | 0x04));
            ms.Write(copy);
        }
        var result = ms.ToArray();
        BitConverter.GetBytes(result.Length - 8).CopyTo(result, 4);
        return result;
    }

    private static (bool, string?) RewriteBytes(string path, Func<byte[], byte[]?> clean)
    {
        var data = clean(File.ReadAllBytes(path));
        if (data is null) return (false, null);
        SafeReplace.Write(path, data);
        return (true, null);
    }
}
