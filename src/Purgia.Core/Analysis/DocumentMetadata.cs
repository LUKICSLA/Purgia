using System.IO.Compression;
using System.Text;
using System.Xml.Linq;
using Purgia.Core.IO;
using Purgia.Core.Util;

namespace Purgia.Core.Analysis;

/// <summary>One metadata value; Personal = names a person, a company, a place or a path</summary>
public sealed record MetaField(string Name, string Value, bool Personal);

/// <summary>Metadata found in a document or picture</summary>
public sealed class DocMeta
{
    public required string Path { get; init; }
    public required string Kind { get; init; }
    public long Size { get; init; }
    public DateTime LastWriteUtc { get; init; }
    public List<MetaField> Fields { get; } = new();
    public List<string> Warnings { get; } = new();
    public bool CanClean { get; set; } = true;
    public string? Error { get; set; }

    public bool HasPersonal => Fields.Any(f => f.Personal);

    /// <summary>"Author, Company, 2 comment authors" - what the file gives away</summary>
    public string Reveals
    {
        get
        {
            var names = Fields.Where(f => f.Personal).Select(f => f.Name).Distinct().ToList();
            return names.Count == 0 ? (Fields.Count > 0 ? "only software and dates" : "") : string.Join(", ", names.Take(5)) + (names.Count > 5 ? $" +{names.Count - 5}" : "");
        }
    }
}

/// <summary>Personal metadata in documents and pictures: PDF, Word/Excel/PowerPoint (new and 97-2003), OpenDocument, JPEG, PNG, WebP</summary>
public static class DocumentMetadata
{
    public static readonly string[] OfficeExt = { ".docx", ".docm", ".dotx", ".dotm", ".xlsx", ".xlsm", ".xltx", ".xltm", ".pptx", ".pptm", ".potx", ".ppsx", ".vsdx" };
    public static readonly string[] OdfExt = { ".odt", ".ods", ".odp", ".odg", ".ott", ".ots", ".otp" };
    public static readonly string[] OleExt = { ".doc", ".dot", ".xls", ".xlt", ".ppt", ".pps", ".pot", ".msg", ".vsd" };
    public static readonly string[] ImageExt = { ".jpg", ".jpeg", ".png", ".webp" };

    public static bool IsSupported(string path)
    {
        var e = System.IO.Path.GetExtension(path).ToLowerInvariant();
        return e == ".pdf" || OfficeExt.Contains(e) || OdfExt.Contains(e) || OleExt.Contains(e) || ImageExt.Contains(e);
    }

    public static List<DocMeta> Scan(string folder, bool onlyPersonal, CancellationToken ct, Action<string>? onFile = null)
    {
        var list = new List<DocMeta>();
        foreach (var f in BigFiles.Find(folder, 1, new PathFilter([]), _ => { }, p => onFile?.Invoke(p), ct, named: n => IsSupported(Path.GetExtension(n).ToString())))
        {
            onFile?.Invoke(f.Path);
            var m = Inspect(f.Path);
            if (m is null) continue;
            if (onlyPersonal && !m.HasPersonal) continue;
            if (m.Fields.Count == 0 && m.Warnings.Count == 0 && m.Error is null) continue;
            list.Add(m);
        }
        return list;
    }

    public static DocMeta? Inspect(string path)
    {
        FileInfo fi;
        try { fi = new FileInfo(path); if (!fi.Exists) return null; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
        var e = fi.Extension.ToLowerInvariant();
        var kind = e switch
        {
            ".pdf" => "PDF",
            ".docx" or ".docm" or ".dotx" or ".dotm" => "Word",
            ".xlsx" or ".xlsm" or ".xltx" or ".xltm" => "Excel",
            ".pptx" or ".pptm" or ".potx" or ".ppsx" => "PowerPoint",
            ".vsdx" or ".vsd" => "Visio",
            ".doc" or ".dot" => "Word 97-2003",
            ".xls" or ".xlt" => "Excel 97-2003",
            ".ppt" or ".pps" or ".pot" => "PowerPoint 97-2003",
            ".msg" => "Outlook message",
            ".odt" or ".ott" => "OpenDocument text",
            ".ods" or ".ots" => "OpenDocument spreadsheet",
            ".odp" or ".otp" => "OpenDocument presentation",
            ".odg" => "OpenDocument drawing",
            ".jpg" or ".jpeg" => "JPEG",
            ".png" => "PNG",
            ".webp" => "WebP",
            _ => e.TrimStart('.').ToUpperInvariant(),
        };
        var m = new DocMeta { Path = path, Kind = kind, Size = fi.Length, LastWriteUtc = fi.LastWriteTimeUtc };
        try
        {
            if (e == ".pdf") PdfMetadata.Inspect(path, m);
            else if (OfficeExt.Contains(e)) InspectOffice(path, m);
            else if (OdfExt.Contains(e)) InspectOdf(path, m);
            else if (OleExt.Contains(e)) OleMetadata.Inspect(path, m);
            else if (e is ".jpg" or ".jpeg") InspectJpeg(path, m);
            else if (e == ".png") InspectPng(File.ReadAllBytes(path), m);
            else if (e == ".webp") InspectWebp(File.ReadAllBytes(path), m);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or System.Xml.XmlException or ArgumentException or IndexOutOfRangeException or OutOfMemoryException)
        {
            m.Error = ex.Message;
            m.CanClean = false;
        }
        return m;
    }

    /// <summary>Removes the personal metadata; false = nothing changed. The file is rewritten, its date is kept</summary>
    public static (bool Changed, string? Note) Clean(string path)
    {
        var e = System.IO.Path.GetExtension(path).ToLowerInvariant();
        var modified = File.GetLastWriteTimeUtc(path);
        (bool, string?) r = e switch
        {
            ".pdf" => PdfMetadata.Clean(path),
            _ when OfficeExt.Contains(e) => Rewrite(path, CleanOffice),
            _ when OdfExt.Contains(e) => Rewrite(path, CleanOdf),
            _ when OleExt.Contains(e) => OleMetadata.Clean(path),
            ".jpg" or ".jpeg" => (PhotoMetadata.Apply(path, all: true), null),
            ".png" => RewriteBytes(path, CleanPng),
            ".webp" => RewriteBytes(path, CleanWebp),
            _ => (false, "Not supported."),
        };
        if (r.Item1)
        {
            try { File.SetLastWriteTimeUtc(path, modified); } catch (IOException) { }
            Log.Write($"METADATA cleaned {path}");
        }
        return r;
    }

    // ------------------------------------------------------------------ Office Open XML

    private static XDocument? Xml(ZipArchive zip, string name)
    {
        var entry = zip.GetEntry(name);
        if (entry is null) return null;
        using var s = entry.Open();
        return Parse(ReadLimited(s));
    }

    private const int MaxUnpacked = 64 << 20;

    /// <summary>The whole stream; a small file made to unpack into gigabytes is refused instead of filling the memory</summary>
    internal static byte[] ReadLimited(Stream s)
    {
        using var ms = new MemoryStream();
        var buffer = new byte[81920];
        for (int n; (n = s.Read(buffer)) > 0;)
        {
            if (ms.Length + n > MaxUnpacked) throw new InvalidDataException("The metadata is unusually large.");
            ms.Write(buffer, 0, n);
        }
        return ms.ToArray();
    }

    /// <summary>From the bytes, not from a string: the file may start with a byte order mark or use another encoding</summary>
    private static XDocument Parse(byte[] xml, LoadOptions options = LoadOptions.None) => XDocument.Load(new MemoryStream(xml), options);

    private static string Text(XDocument? d, string local) =>
        d?.Descendants().FirstOrDefault(x => x.Name.LocalName == local)?.Value.Trim() ?? "";

    private static void Add(DocMeta m, string name, string value, bool personal)
    {
        if (!string.IsNullOrWhiteSpace(value)) m.Fields.Add(new MetaField(name, value.Trim(), personal));
    }

    public static void InspectOffice(string path, DocMeta m)
    {
        using var zip = ZipFile.OpenRead(path);
        var core = Xml(zip, "docProps/core.xml");
        Add(m, "Author", Text(core, "creator"), true);
        Add(m, "Last saved by", Text(core, "lastModifiedBy"), true);
        Add(m, "Title", Text(core, "title"), false);
        Add(m, "Subject", Text(core, "subject"), false);
        Add(m, "Keywords", Text(core, "keywords"), false);
        Add(m, "Comments", Text(core, "description"), true);
        Add(m, "Category", Text(core, "category"), false);
        Add(m, "Created", Text(core, "created"), false);
        Add(m, "Modified", Text(core, "modified"), false);
        Add(m, "Last printed", Text(core, "lastPrinted"), true);
        Add(m, "Revision", Text(core, "revision"), false);
        var app = Xml(zip, "docProps/app.xml");
        Add(m, "Application", (Text(app, "Application") + " " + Text(app, "AppVersion")).Trim(), false);
        Add(m, "Company", Text(app, "Company"), true);
        Add(m, "Manager", Text(app, "Manager"), true);
        Add(m, "Template", Text(app, "Template"), Text(app, "Template").Contains('\\'));
        var editing = Text(app, "TotalTime");
        if (editing.Length > 0 && editing != "0") Add(m, "Editing time", editing + " min", false);
        var custom = Xml(zip, "docProps/custom.xml");
        foreach (var p in custom?.Descendants().Where(x => x.Name.LocalName == "property") ?? Enumerable.Empty<XElement>())
            Add(m, "Custom: " + (string?)p.Attribute("name"), p.Value, true);

        // people who commented or changed the document
        var authors = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in zip.Entries.Where(en => en.FullName.EndsWith(".xml", StringComparison.OrdinalIgnoreCase) && IsAuthorPart(en.FullName)))
        {
            using var s = entry.Open();
            var d = Parse(ReadLimited(s));
            foreach (var a in d.Descendants().Attributes().Where(at => at.Name.LocalName is "author" or "displayName" || (at.Name.LocalName == "name" && at.Parent?.Name.LocalName is "cmAuthor" or "author")))
                if (a.Value.Trim().Length > 0) authors.Add(a.Value.Trim());
            foreach (var el in d.Descendants().Where(x => x.Name.LocalName == "author" && !x.HasElements))
                if (el.Value.Trim().Length > 0) authors.Add(el.Value.Trim());
        }
        authors.Remove("Author");
        if (authors.Count > 0) Add(m, "Comment and change authors", string.Join(", ", authors.Take(8)) + (authors.Count > 8 ? ", ..." : ""), true);
        if (zip.Entries.Any(en => en.FullName.StartsWith("docProps/thumbnail", StringComparison.OrdinalIgnoreCase))) m.Warnings.Add("Contains a preview picture of the first page");
        if (zip.Entries.Any(en => en.FullName.EndsWith("vbaProject.bin", StringComparison.OrdinalIgnoreCase))) m.Warnings.Add("Contains macros");
        if (zip.Entries.Any(en => en.FullName.Contains("printerSettings", StringComparison.OrdinalIgnoreCase))) m.Warnings.Add("Contains printer settings (printer name)");
        if (zip.Entries.Any(en => en.FullName.Contains("/embeddings/", StringComparison.OrdinalIgnoreCase))) m.Warnings.Add("Contains embedded files - they keep their own metadata");
    }

    private static bool IsAuthorPart(string name)
    {
        var n = name.ToLowerInvariant();
        return n.StartsWith("word/") || n.StartsWith("xl/comments") || n.StartsWith("xl/threadedcomments") || n.StartsWith("xl/persons")
            || n == "ppt/commentauthors.xml" || n == "ppt/authors.xml" || n.StartsWith("ppt/comments/");
    }

    /// <summary>New content for an entry, null = keep, empty array = remove the entry</summary>
    private static byte[]? CleanOffice(string name, Func<byte[]> read)
    {
        var n = name.ToLowerInvariant();
        if (n.StartsWith("docprops/thumbnail")) return Array.Empty<byte>();
        if (n == "docprops/core.xml")
        {
            var d = Parse(read());
            foreach (var x in d.Root!.Elements().Where(x => x.Name.LocalName is not ("created" or "modified")).ToList()) x.Remove();
            return Save(d);
        }
        if (n == "docprops/app.xml")
        {
            var d = Parse(read());
            foreach (var x in d.Root!.Elements().Where(x => x.Name.LocalName is "Company" or "Manager" or "TotalTime" or "Template" or "HyperlinkBase").ToList()) x.Remove();
            return Save(d);
        }
        if (n == "docprops/custom.xml")
        {
            var d = Parse(read());
            d.Root!.RemoveNodes();
            return Save(d);
        }
        if (n == "_rels/.rels")
        {
            var d = Parse(read());
            foreach (var r in d.Root!.Elements().Where(r => ((string?)r.Attribute("Target") ?? "").Contains("thumbnail", StringComparison.OrdinalIgnoreCase)).ToList()) r.Remove();
            return Save(d);
        }
        if (n.EndsWith(".xml") && IsAuthorPart(name))
        {
            var bytes = read();
            var text = Encoding.UTF8.GetString(bytes);
            if (!text.Contains("author", StringComparison.OrdinalIgnoreCase) && !text.Contains("displayName", StringComparison.Ordinal)) return null;
            var d = Parse(bytes, LoadOptions.PreserveWhitespace);
            bool changed = false;
            foreach (var a in d.Descendants().Attributes().ToList())
            {
                var local = a.Name.LocalName;
                if (local is "author" or "displayName" || (local == "name" && a.Parent?.Name.LocalName is "cmAuthor" or "author"))
                { if (a.Value != "Author") { a.Value = "Author"; changed = true; } }
                else if (local is "initials") { if (a.Value != "A") { a.Value = "A"; changed = true; } }
                else if (local is "userId" or "providerId") { a.Value = ""; changed = true; }
            }
            foreach (var el in d.Descendants().Where(x => x.Name.LocalName == "author" && !x.HasElements).ToList())
                if (el.Value != "Author") { el.Value = "Author"; changed = true; }
            foreach (var el in d.Descendants().Where(x => x.Name.LocalName == "presenceInfo").ToList()) { el.Remove(); changed = true; }
            return changed ? Save(d) : null;
        }
        return null;
    }

    private static byte[] Save(XDocument d)
    {
        using var ms = new MemoryStream();
        using (var w = System.Xml.XmlWriter.Create(ms, new System.Xml.XmlWriterSettings { Encoding = new UTF8Encoding(false), Indent = false }))
            d.Save(w);
        return ms.ToArray();
    }

    /// <summary>Copies a zip entry by entry, letting the cleaner change or drop entries; replaces the file only when something changed and the result opens</summary>
    private static (bool, string?) Rewrite(string path, Func<string, Func<byte[]>, byte[]?> clean)
    {
        var temp = SafeReplace.TempFor(path);
        bool changed = false;
        try
        {
            using (var src = ZipFile.OpenRead(path))
            using (var fs = new FileStream(temp, FileMode.Create, FileAccess.Write))
            using (var dst = new ZipArchive(fs, ZipArchiveMode.Create))
            {
                // OpenDocument needs "mimetype" first and stored
                foreach (var e in src.Entries.OrderBy(e => e.FullName == "mimetype" ? 0 : 1))
                {
                    byte[] Read() { using var s = e.Open(); return ReadLimited(s); }
                    var data = clean(e.FullName, Read);
                    if (data is { Length: 0 }) { changed = true; continue; }
                    if (data is not null) changed = true;
                    var level = e.FullName == "mimetype" ? CompressionLevel.NoCompression : CompressionLevel.Optimal;
                    var ne = dst.CreateEntry(e.FullName, level);
                    ne.LastWriteTime = e.LastWriteTime;
                    using var os = ne.Open();
                    if (data is not null) os.Write(data);
                    else { using var s = e.Open(); s.CopyTo(os); }
                }
            }
            if (!changed) { File.Delete(temp); return (false, null); }
            // the result must open and parse
            using (var check = ZipFile.OpenRead(temp)) { _ = check.Entries.Count; }
            SafeReplace.Swap(temp, path);
            return (true, null);
        }
        finally { SafeReplace.TryDelete(temp); }
    }

    // ------------------------------------------------------------------ OpenDocument

    public static void InspectOdf(string path, DocMeta m)
    {
        using var zip = ZipFile.OpenRead(path);
        var meta = Xml(zip, "meta.xml");
        Add(m, "Author", Text(meta, "initial-creator"), true);
        Add(m, "Last saved by", Text(meta, "creator"), true);
        Add(m, "Title", Text(meta, "title"), false);
        Add(m, "Subject", Text(meta, "subject"), false);
        Add(m, "Comments", Text(meta, "description"), true);
        Add(m, "Created", Text(meta, "creation-date"), false);
        Add(m, "Modified", Text(meta, "date"), false);
        Add(m, "Printed by", Text(meta, "printed-by"), true);
        Add(m, "Application", Text(meta, "generator"), false);
        Add(m, "Editing time", Text(meta, "editing-duration"), false);
        var template = meta?.Descendants().FirstOrDefault(x => x.Name.LocalName == "template")?.Attributes().FirstOrDefault(a => a.Name.LocalName == "href")?.Value ?? "";
        Add(m, "Template", template, template.Contains('/') || template.Contains('\\'));
        foreach (var u in meta?.Descendants().Where(x => x.Name.LocalName == "user-defined") ?? Enumerable.Empty<XElement>())
            Add(m, "Custom: " + u.Attributes().FirstOrDefault(a => a.Name.LocalName == "name")?.Value, u.Value, true);
        var authors = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var part in new[] { "content.xml", "styles.xml" })
        {
            var d = Xml(zip, part);
            foreach (var c in d?.Descendants().Where(x => x.Name.LocalName == "creator" && x.Parent?.Name.LocalName is "annotation" or "changed-region" or "change-info") ?? Enumerable.Empty<XElement>())
                if (c.Value.Trim().Length > 0) authors.Add(c.Value.Trim());
        }
        authors.Remove("Author");
        if (authors.Count > 0) Add(m, "Comment and change authors", string.Join(", ", authors.Take(8)), true);
        if (zip.GetEntry("Thumbnails/thumbnail.png") is not null) m.Warnings.Add("Contains a preview picture of the first page");
    }

    private static byte[]? CleanOdf(string name, Func<byte[]> read)
    {
        if (name == "Thumbnails/thumbnail.png") return Array.Empty<byte>();
        if (name == "meta.xml")
        {
            var d = Parse(read());
            foreach (var x in d.Descendants().Where(x => x.Name.LocalName is "initial-creator" or "creator" or "printed-by" or "print-date" or "editing-duration"
                         or "editing-cycles" or "template" or "user-defined" or "description").ToList()) x.Remove();
            return Save(d);
        }
        if (name == "META-INF/manifest.xml")
        {
            var d = Parse(read());
            var thumbs = d.Descendants().Where(x => x.Attributes().Any(a => a.Name.LocalName == "full-path" && a.Value.StartsWith("Thumbnails/", StringComparison.Ordinal))).ToList();
            if (thumbs.Count == 0) return null;
            foreach (var t in thumbs) t.Remove();
            return Save(d);
        }
        if (name is "content.xml" or "styles.xml")
        {
            var bytes = read();
            var text = Encoding.UTF8.GetString(bytes);
            if (!text.Contains("dc:creator", StringComparison.Ordinal)) return null;
            var d = Parse(bytes, LoadOptions.PreserveWhitespace);
            bool changed = false;
            foreach (var c in d.Descendants().Where(x => x.Name.LocalName == "creator" && x.Parent?.Name.LocalName is "annotation" or "changed-region" or "change-info").ToList())
                if (c.Value != "Author") { c.Value = "Author"; changed = true; }
            return changed ? Save(d) : null;
        }
        return null;
    }

    // ------------------------------------------------------------------ pictures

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
