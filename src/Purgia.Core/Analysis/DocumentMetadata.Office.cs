using System.IO.Compression;
using System.Text;
using System.Xml.Linq;
using Purgia.Core.IO;

namespace Purgia.Core.Analysis;

public static partial class DocumentMetadata
{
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

        // where it was saved last ("C:\\Users\\name\\...") and who has it reserved for writing
        foreach (var part in zip.Entries.Where(en => IsWorkbook(en.FullName)).Select(en => en.FullName).ToList())
        {
            var book = Xml(zip, part);
            Add(m, "Saved in", book?.Descendants().FirstOrDefault(x => x.Name.LocalName == "absPath")?.Attribute("url")?.Value ?? "", true);
            Add(m, "Reserved by", book?.Descendants().FirstOrDefault(x => x.Name.LocalName == "fileSharing")?.Attribute("userName")?.Value ?? "", true);
        }
        foreach (var part in zip.Entries.Where(en => IsWordLinks(en.FullName)).Select(en => en.FullName).ToList())
            foreach (var t in TemplateLinks(Xml(zip, part)))
                Add(m, "Template path", t.Value, true);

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
        if (zip.Entries.Any(en => en.FullName.StartsWith("_xmlsignatures/", StringComparison.OrdinalIgnoreCase))) m.MarkSigned();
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

    private static bool IsWorkbook(string name) => name.StartsWith("xl/workbook", StringComparison.OrdinalIgnoreCase) && name.EndsWith(".xml", StringComparison.OrdinalIgnoreCase);

    private static bool IsWordLinks(string name) => name.StartsWith("word/_rels/settings", StringComparison.OrdinalIgnoreCase);

    /// <summary>Links to the template with a folder in them; the plain name says nothing about the owner</summary>
    private static List<XAttribute> TemplateLinks(XDocument? links) =>
        links?.Descendants().Where(r => ((string?)r.Attribute("Type") ?? "").EndsWith("/attachedTemplate", StringComparison.Ordinal))
            .Select(r => r.Attribute("Target")).OfType<XAttribute>().Where(t => t.Value.IndexOfAny(['/', '\\']) >= 0).ToList() ?? [];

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
        if (IsWorkbook(name))
        {
            var d = Parse(read(), LoadOptions.PreserveWhitespace);
            bool changed = false;
            foreach (var path in d.Descendants().Where(x => x.Name.LocalName == "absPath").ToList())
            {
                // it is alone in a block for newer versions of Excel, which must not stay empty
                var block = path.Ancestors().FirstOrDefault(x => x.Name.LocalName == "AlternateContent");
                (block is not null && block.Descendants().All(x => x == path || x.Name.LocalName is "Choice" or "Fallback") ? block : path).Remove();
                changed = true;
            }
            foreach (var user in d.Descendants().Where(x => x.Name.LocalName == "fileSharing").Attributes("userName").ToList()) { user.Remove(); changed = true; }
            return changed ? Save(d) : null;
        }
        if (IsWordLinks(name))
        {
            var d = Parse(read());
            var links = TemplateLinks(d);
            foreach (var t in links) t.Value = "Normal.dotm"; // the document refers to the link, so it has to lead somewhere
            return links.Count > 0 ? Save(d) : null;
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
        var initials = new HashSet<string>(StringComparer.Ordinal);
        foreach (var part in new[] { "content.xml", "styles.xml" })
        {
            var d = Xml(zip, part);
            foreach (var c in d?.Descendants().Where(x => x.Name.LocalName == "creator" && x.Parent?.Name.LocalName is "annotation" or "changed-region" or "change-info") ?? Enumerable.Empty<XElement>())
                if (c.Value.Trim().Length > 0) authors.Add(c.Value.Trim());
            foreach (var i in d?.Descendants().Where(x => IsInitials(x) && x.Value.Trim() is not ("" or "A")) ?? [])
                initials.Add(i.Value.Trim());
        }
        authors.Remove("Author");
        if (authors.Count > 0) Add(m, "Comment and change authors", string.Join(", ", authors.Take(8)), true);
        if (initials.Count > 0) Add(m, "Comment initials", string.Join(", ", initials.Take(8)), true);
        Add(m, "Printer", PrinterItems(Xml(zip, "settings.xml")).FirstOrDefault(x => x.Attributes().Any(a => a.Value == "PrinterName"))?.Value ?? "", false);
        if (zip.GetEntry("META-INF/documentsignatures.xml") is not null) m.MarkSigned();
        if (zip.GetEntry("Thumbnails/thumbnail.png") is not null) m.Warnings.Add("Contains a preview picture of the first page");
    }

    private static bool IsInitials(XElement x) => x.Name.LocalName is "creator-initials" or "sender-initials";

    /// <summary>Name and settings of the printer the document was last set up for</summary>
    private static List<XElement> PrinterItems(XDocument? settings) =>
        settings?.Descendants().Where(x => x.Name.LocalName == "config-item" && x.Value.Length > 0
            && x.Attributes().Any(a => a.Name.LocalName == "name" && a.Value is "PrinterName" or "PrinterSetup")).ToList() ?? [];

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
        if (name == "settings.xml")
        {
            var d = Parse(read(), LoadOptions.PreserveWhitespace);
            var printer = PrinterItems(d);
            foreach (var x in printer) x.Value = "";
            return printer.Count > 0 ? Save(d) : null;
        }
        if (name is "content.xml" or "styles.xml")
        {
            var bytes = read();
            var text = Encoding.UTF8.GetString(bytes);
            if (!text.Contains("dc:creator", StringComparison.Ordinal) && !text.Contains("-initials", StringComparison.Ordinal)) return null;
            var d = Parse(bytes, LoadOptions.PreserveWhitespace);
            bool changed = false;
            foreach (var c in d.Descendants().Where(x => x.Name.LocalName == "creator" && x.Parent?.Name.LocalName is "annotation" or "changed-region" or "change-info").ToList())
                if (c.Value != "Author") { c.Value = "Author"; changed = true; }
            foreach (var i in d.Descendants().Where(IsInitials).ToList())
                if (i.Value is not ("" or "A")) { i.Value = "A"; changed = true; }
            return changed ? Save(d) : null;
        }
        return null;
    }
}
