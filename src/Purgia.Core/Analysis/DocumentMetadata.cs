using Purgia.Core.IO;
using Purgia.Core.Util;

namespace Purgia.Core.Analysis;

/// <summary>Personal metadata in documents and pictures: PDF, Word/Excel/PowerPoint (new and 97-2003), OpenDocument, JPEG, PNG, WebP</summary>
public static partial class DocumentMetadata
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
        (bool, string?) r;
        try { r = CleanAs(path, e); }
        catch (Exception ex) when (ex is ArgumentException or IndexOutOfRangeException) { throw new InvalidDataException("The file is damaged.", ex); }
        if (r.Item1)
        {
            try { File.SetLastWriteTimeUtc(path, modified); } catch (IOException) { }
            Log.Write($"METADATA cleaned {path}");
            if (e is not (".jpg" or ".jpeg")) ActivityStore.Count(ActivityCounter.MetadataRemoved); // PhotoMetadata counts those
        }
        return r;
    }

    private static (bool Changed, string? Note) CleanAs(string path, string extension) =>
        extension switch
        {
            ".pdf" => PdfMetadata.Clean(path),
            _ when OfficeExt.Contains(extension) => Rewrite(path, CleanOffice),
            _ when OdfExt.Contains(extension) => Rewrite(path, CleanOdf),
            _ when OleExt.Contains(extension) => OleMetadata.Clean(path),
            ".jpg" or ".jpeg" => (PhotoMetadata.Apply(path, all: true), null),
            ".png" => RewriteBytes(path, CleanPng),
            ".webp" => RewriteBytes(path, CleanWebp),
            _ => (false, "Not supported."),
        };
}
