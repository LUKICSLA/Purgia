using System.Buffers.Binary;
using System.Text;
using Purgia.Core.IO;
using Purgia.Core.Util;

namespace Purgia.Core.Analysis;

/// <summary>What a photo reveals about its owner</summary>
public sealed record PhotoInfo(string Path, long Size, DateTime LastWriteUtc, double? Latitude, double? Longitude, bool XmpLocation,
    string Camera, DateTime? Taken, bool HasMetadata)
{
    public bool HasLocation => Latitude is not null || XmpLocation;
}

/// <summary>Finds JPEG photos with GPS location and removes it losslessly (the image data is never re-encoded)</summary>
public static class PhotoMetadata
{
    private readonly record struct Segment(int Marker, int Offset, int Length); // Offset of FF xx, Length incl. the 2 length bytes

    private static List<Segment>? Segments(byte[] d, out int sos)
    {
        sos = -1;
        if (d.Length < 4 || d[0] != 0xFF || d[1] != 0xD8) return null;
        var list = new List<Segment>();
        int pos = 2;
        while (pos + 4 <= d.Length)
        {
            if (d[pos] != 0xFF) return null;
            int m = d[pos + 1];
            if (m == 0xFF) { pos++; continue; }
            if (m == 0xDA) { sos = pos; return list; }
            if (m is 0xD8 or 0x01 or >= 0xD0 and <= 0xD7) { pos += 2; continue; }
            int len = BinaryPrimitives.ReadUInt16BigEndian(d.AsSpan(pos + 2));
            if (len < 2 || pos + 2 + len > d.Length) return null;
            list.Add(new Segment(m, pos, len));
            pos += 2 + len;
        }
        return null;
    }

    private static bool IsExif(byte[] d, Segment s) => s.Marker == 0xE1 && s.Length >= 16 && Encoding.ASCII.GetString(d, s.Offset + 4, 6) == "Exif\0\0";

    private static bool IsXmpWithLocation(byte[] d, Segment s)
    {
        const string ns = "http://ns.adobe.com/xap/1.0/";
        if (s.Marker != 0xE1 || s.Length < ns.Length + 3 || Encoding.ASCII.GetString(d, s.Offset + 4, ns.Length) != ns) return false;
        var xml = Encoding.UTF8.GetString(d, s.Offset + 4, s.Length - 2);
        return xml.Contains("GPSLatitude", StringComparison.Ordinal) || xml.Contains("GPSLongitude", StringComparison.Ordinal);
    }

    /// <summary>TIFF reader over the Exif block of one segment</summary>
    private sealed class Tiff(byte[] d, int start, int end)
    {
        public readonly int Start = start;
        private readonly bool _le = d[start] == 'I';
        public bool In(long off, long len) => off >= 0 && Start + off + len <= end;
        public int U16(long off) => In(off, 2) ? (_le ? BinaryPrimitives.ReadUInt16LittleEndian(d.AsSpan((int)(Start + off))) : BinaryPrimitives.ReadUInt16BigEndian(d.AsSpan((int)(Start + off)))) : -1;
        public long U32(long off) => In(off, 4) ? (_le ? BinaryPrimitives.ReadUInt32LittleEndian(d.AsSpan((int)(Start + off))) : BinaryPrimitives.ReadUInt32BigEndian(d.AsSpan((int)(Start + off)))) : -1;
        public string Ascii(long off, long n) => In(off, n) ? Encoding.ASCII.GetString(d, (int)(Start + off), (int)n).TrimEnd('\0', ' ') : "";

        private static readonly int[] TypeSize = { 0, 1, 1, 2, 4, 8, 1, 1, 2, 4, 8, 4, 8, 4 };

        /// <summary>Entries of an IFD: tag, type, count, offset of the value (relative to TIFF start)</summary>
        public IEnumerable<(int Tag, int Type, long Count, long ValueAt)> Entries(long ifd)
        {
            int n = U16(ifd);
            if (n is < 0 or > 1000) yield break;
            for (int i = 0; i < n; i++)
            {
                long e = ifd + 2 + i * 12;
                int tag = U16(e), type = U16(e + 2);
                long count = U32(e + 4);
                if (tag < 0 || type is < 1 or > 13 || count < 0) continue;
                long bytes = count * TypeSize[type];
                yield return (tag, type, count, bytes > 4 ? U32(e + 8) : e + 8);
            }
        }

        public long ByteLength(int type, long count) => type is >= 1 and <= 13 ? count * TypeSize[type] : 0;

        public double? Rational3(long at)
        {
            double v = 0;
            for (int i = 0; i < 3; i++)
            {
                long num = U32(at + i * 8), den = U32(at + i * 8 + 4);
                if (num < 0 || den <= 0) return i == 0 ? null : v;
                v += (double)num / den / Math.Pow(60, i);
            }
            return v;
        }
    }

    private static Tiff? OpenExif(byte[] d, Segment s)
    {
        int start = s.Offset + 10, end = s.Offset + 2 + s.Length;
        if (start + 8 > end || !((d[start] == 'I' && d[start + 1] == 'I') || (d[start] == 'M' && d[start + 1] == 'M'))) return null;
        var t = new Tiff(d, start, end);
        return t.U16(2) == 42 ? t : null;
    }

    public static PhotoInfo? Inspect(string path)
    {
        byte[] d;
        var fi = new FileInfo(path);
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            d = new byte[(int)Math.Min(fs.Length, 1 << 20)]; // metadata sits before the image data
            fs.ReadExactly(d);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
        return Inspect(d, path, fi.Length, fi.LastWriteTimeUtc);
    }

    public static PhotoInfo? Inspect(byte[] d, string path, long size, DateTime modifiedUtc)
    {
        var segs = Segments(d, out _);
        if (segs is null) return null;
        double? lat = null, lon = null;
        string camera = "";
        DateTime? taken = null;
        bool xmp = segs.Any(s => IsXmpWithLocation(d, s));
        bool any = segs.Any(s => s.Marker is 0xE1 or 0xED or 0xFE);
        foreach (var s in segs.Where(s => IsExif(d, s)))
        {
            if (OpenExif(d, s) is not { } t) continue;
            string make = "", model = "";
            foreach (var e in t.Entries(t.U32(4)))
            {
                if (e.Tag == 0x010F) make = t.Ascii(e.ValueAt, Math.Min(e.Count, 64));
                else if (e.Tag == 0x0110) model = t.Ascii(e.ValueAt, Math.Min(e.Count, 64));
                else if (e.Tag == 0x8769)
                {
                    foreach (var x in t.Entries(t.U32(e.ValueAt)))
                    {
                        if (x.Tag == 0x9003 && DateTime.TryParseExact(t.Ascii(x.ValueAt, 19), "yyyy:MM:dd HH:mm:ss", null, System.Globalization.DateTimeStyles.None, out var dt))
                            taken = dt;
                    }
                }
                else if (e.Tag == 0x8825)
                {
                    string latRef = "N", lonRef = "E";
                    foreach (var g in t.Entries(t.U32(e.ValueAt)))
                    {
                        if (g.Tag == 1) latRef = t.Ascii(g.ValueAt, 1);
                        else if (g.Tag == 2 && g.Count == 3) lat = t.Rational3(g.ValueAt);
                        else if (g.Tag == 3) lonRef = t.Ascii(g.ValueAt, 1);
                        else if (g.Tag == 4 && g.Count == 3) lon = t.Rational3(g.ValueAt);
                    }
                    if (lat is { } la && latRef == "S") lat = -la;
                    if (lon is { } lo && lonRef == "W") lon = -lo;
                    if (lat == 0 && lon == 0) lat = lon = null; // empty GPS block
                }
            }
            camera = model.StartsWith(make, StringComparison.OrdinalIgnoreCase) || make.Length == 0 ? model : $"{make} {model}".Trim();
        }
        return new PhotoInfo(path, size, modifiedUtc, lat is null || lon is null ? null : lat, lat is null || lon is null ? null : lon, xmp, camera, taken, any);
    }

    public static List<PhotoInfo> Scan(string folder, bool onlyWithLocation, CancellationToken ct, Action<string>? onFile = null)
    {
        LiveLog.Section($"Photo privacy: {folder}");
        var list = new List<PhotoInfo>();
        static bool IsJpeg(ReadOnlySpan<char> name)
        {
            var ext = Path.GetExtension(name);
            return ext.Equals(".jpg", StringComparison.OrdinalIgnoreCase) || ext.Equals(".jpeg", StringComparison.OrdinalIgnoreCase)
                || ext.Equals(".jfif", StringComparison.OrdinalIgnoreCase) || ext.Equals(".jpe", StringComparison.OrdinalIgnoreCase);
        }
        foreach (var f in BigFiles.Find(folder, 1, new PathFilter([]), _ => { }, p => onFile?.Invoke(p), ct, named: IsJpeg))
        {
            onFile?.Invoke(f.Path);
            if (Inspect(f.Path) is { } p && (p.HasLocation || !onlyWithLocation && p.HasMetadata)) list.Add(p);
        }
        LiveLog.Done($"Photos: {list.Count:N0} " + (onlyWithLocation ? "with location" : "with metadata"));
        return list;
    }

    // ------------------------------------------------------------------ editing

    /// <summary>Removes the GPS block and XMP location; the picture and other data stay untouched</summary>
    public static byte[]? RemoveLocation(byte[] d)
    {
        var segs = Segments(d, out _);
        if (segs is null) return null;
        var output = (byte[])d.Clone();
        bool changed = false;
        foreach (var s in segs.Where(s => IsExif(output, s)))
        {
            if (OpenExif(output, s) is not { } t) continue;
            foreach (var e in t.Entries(t.U32(4)).Where(e => e.Tag == 0x8825).ToList())
            {
                long gps = t.U32(e.ValueAt);
                int n = t.U16(gps);
                if (n <= 0) continue;
                foreach (var g in t.Entries(gps).ToList())
                {
                    long bytes = t.ByteLength(g.Type, g.Count);
                    if (bytes > 4 && t.In(g.ValueAt, bytes)) Array.Clear(output, (int)(t.Start + g.ValueAt), (int)bytes);
                }
                // empty the directory itself: entries, next pointer, count
                if (t.In(gps, 2 + n * 12 + 4)) Array.Clear(output, (int)(t.Start + gps), 2 + n * 12 + 4);
                changed = true;
            }
        }
        var xmp = segs.Where(s => IsXmpWithLocation(output, s)).ToList();
        if (xmp.Count > 0)
        {
            output = Without(output, xmp);
            changed = true;
        }
        return changed ? output : null;
    }

    /// <summary>Removes all metadata (Exif, XMP, IPTC, comments) but keeps orientation, color profile and the picture</summary>
    public static byte[]? RemoveAll(byte[] d)
    {
        var segs = Segments(d, out int sos);
        if (segs is null || sos < 0) return null;
        int orientation = 1;
        foreach (var s in segs.Where(s => IsExif(d, s)))
            if (OpenExif(d, s) is { } t)
                foreach (var e in t.Entries(t.U32(4)))
                    if (e.Tag == 0x0112) orientation = t.U16(e.ValueAt);

        bool Keep(Segment s) => s.Marker switch
        {
            0xE0 or 0xEE => true,                                                                         // JFIF, Adobe color transform
            0xE2 => Encoding.ASCII.GetString(d, s.Offset + 4, Math.Min(11, s.Length - 2)) == "ICC_PROFILE", // color profile
            >= 0xE1 and <= 0xEF or 0xFE => false,                                                         // Exif, XMP, IPTC, comments...
            _ => true,
        };
        var drop = segs.Where(s => !Keep(s)).ToList();
        if (drop.Count == 0) return null;

        using var ms = new MemoryStream();
        ms.Write(d, 0, 2);
        bool exifWritten = orientation is < 2 or > 8;
        foreach (var s in segs.Where(Keep))
        {
            ms.Write(d, s.Offset, s.Length + 2);
            if (!exifWritten && s.Marker == 0xE0) { WriteOrientation(ms, orientation); exifWritten = true; }
        }
        if (!exifWritten) WriteOrientation(ms, orientation);
        ms.Write(d, sos, d.Length - sos);
        return ms.ToArray();
    }

    private static void WriteOrientation(Stream s, int orientation)
    {
        // Exif with one tag: Orientation (big-endian TIFF)
        byte[] seg =
        {
            0xFF, 0xE1, 0x00, 0x22, (byte)'E', (byte)'x', (byte)'i', (byte)'f', 0, 0,
            (byte)'M', (byte)'M', 0, 42, 0, 0, 0, 8,
            0, 1, 0x01, 0x12, 0, 3, 0, 0, 0, 1, 0, (byte)orientation, 0, 0,
            0, 0, 0, 0,
        };
        s.Write(seg);
    }

    private static byte[] Without(byte[] d, List<Segment> remove)
    {
        using var ms = new MemoryStream();
        int pos = 0;
        foreach (var s in remove.OrderBy(s => s.Offset))
        {
            ms.Write(d, pos, s.Offset - pos);
            pos = s.Offset + 2 + s.Length;
        }
        ms.Write(d, pos, d.Length - pos);
        return ms.ToArray();
    }

    /// <summary>Applies the edit to the file in place (keeps its dates); false when there was nothing to remove</summary>
    public static bool Apply(string path, bool all)
    {
        var d = File.ReadAllBytes(path);
        var result = all ? RemoveAll(d) : RemoveLocation(d);
        if (result is null) return false;
        var info = new FileInfo(path);
        DateTime created = info.CreationTimeUtc, modified = info.LastWriteTimeUtc;
        var tmp = path + ".purgia-tmp";
        File.WriteAllBytes(tmp, result);
        File.Move(tmp, path, overwrite: true);
        try { File.SetCreationTimeUtc(path, created); File.SetLastWriteTimeUtc(path, modified); } catch { }
        Log.Write($"PHOTO {(all ? "metadata" : "location")} removed: {path}");
        return true;
    }
}
