using System.Globalization;
using System.IO.Compression;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace Purgia.Core.Recovery;

/// <summary>Searches the content of deleted files for a text: plain text (UTF-8, UTF-16), Office / OpenDocument documents and PDF</summary>
public static partial class ContentSearch
{
    public const int MaxBytes = 32 << 20;

    [GeneratedRegex("<[^>]+>")]
    private static partial Regex Tags();

    /// <summary>Finds the files that contain the text; what cannot be read or is too large is left out</summary>
    /// <param name="hits">Filled during the search, so a cancelled one keeps what it found</param>
    /// <param name="progress">Called before every file: what is read and the share done</param>
    public static void Find(RecoveryVolume volume, IReadOnlyList<DeletedFile> files, string text, ISet<DeletedFile> hits, Action<string, double?>? progress, CancellationToken ct)
    {
        long total = files.Sum(f => f.Size), read = 0;
        for (int i = 0; i < files.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var f = files[i];
            progress?.Invoke($"{i + 1:N0} / {files.Count:N0} · {f.Name}", total > 0 ? (double)read / total : null);
            read += f.Size;
            if (!CanSearch(f)) continue;
            try
            {
                if (Contains(volume.ReadContent(f, (int)f.Size), text)) hits.Add(f);
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException) { }
        }
    }

    public static bool CanSearch(DeletedFile f) => f.CanRecover && f.Size is > 0 and <= MaxBytes;

    public static bool Contains(byte[] data, string text)
    {
        if (string.IsNullOrWhiteSpace(text) || data.Length == 0) return false;
        text = text.Trim();
        if (data.Length > 4 && data[0] == 'P' && data[1] == 'K' && data[2] == 3 && data[3] == 4) return ZipContains(data, text);
        if (data.Length > 5 && data[0] == '%' && data[1] == 'P' && data[2] == 'D' && data[3] == 'F' && PdfContains(data, text)) return true;
        return PlainContains(data, text);
    }

    /// <summary>UTF-8 and what older programs wrote: the code page of this Windows and the Central European one</summary>
    private static readonly Lazy<Encoding[]> Accented = new(() =>
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var pages = new[] { CultureInfo.CurrentCulture.TextInfo.ANSICodePage, 1250 }.Where(p => p is > 0 and not (1252 or 65001)).Distinct();
        return [Encoding.UTF8, .. pages.Select(Encoding.GetEncoding)];
    });

    private static bool PlainContains(byte[] data, string text)
    {
        // Latin1 keeps every byte - finds ASCII text in any 8-bit file; UTF-8 and UTF-16 cover the rest
        if (Encoding.Latin1.GetString(data).Contains(text, StringComparison.OrdinalIgnoreCase)) return true;
        if (text.Any(c => c > 127) && Accented.Value.Any(e => e.GetString(data).Contains(text, StringComparison.OrdinalIgnoreCase))) return true;
        return Encoding.Unicode.GetString(data).Contains(text, StringComparison.OrdinalIgnoreCase)
            || data.Length > 1 && Encoding.Unicode.GetString(data, 1, data.Length - 1).Contains(text, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>DOCX / XLSX / PPTX / ODT...: the text lives in XML parts, Word may split words between tags</summary>
    private static bool ZipContains(byte[] data, string text)
    {
        try
        {
            using var zip = new ZipArchive(new MemoryStream(data), ZipArchiveMode.Read);
            foreach (var e in zip.Entries)
            {
                if (!e.FullName.EndsWith(".xml", StringComparison.OrdinalIgnoreCase) && !e.FullName.EndsWith(".txt", StringComparison.OrdinalIgnoreCase)) continue;
                if (e.Length > MaxBytes) continue;
                using var r = new StreamReader(e.Open(), Encoding.UTF8);
                var xml = r.ReadToEnd();
                if (WebUtility.HtmlDecode(Tags().Replace(xml, "")).Contains(text, StringComparison.OrdinalIgnoreCase) || xml.Contains(text, StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }
        catch (InvalidDataException)
        {
            return PlainContains(data, text); // damaged archive - at least the stored parts
        }
    }

    /// <summary>PDF text sits mostly in compressed streams</summary>
    private static bool PdfContains(byte[] data, string text)
    {
        var raw = Encoding.Latin1.GetString(data);
        int pos = 0, streams = 0;
        while ((pos = raw.IndexOf("stream", pos, StringComparison.Ordinal)) >= 0 && streams++ < 20000)
        {
            int start = pos + 6;
            if (start < raw.Length && raw[start] == '\r') start++;
            if (start < raw.Length && raw[start] == '\n') start++;
            int end = raw.IndexOf("endstream", start, StringComparison.Ordinal);
            if (end < 0) break;
            try
            {
                using var z = new ZLibStream(new MemoryStream(data, start, end - start), CompressionMode.Decompress);
                using var ms = new MemoryStream();
                z.CopyTo(ms);
                var content = Encoding.Latin1.GetString(ms.ToArray());
                // text operators keep strings in (...) - joining them handles words split by kerning
                if (content.Contains(text, StringComparison.OrdinalIgnoreCase) || JoinStrings(content).Contains(text, StringComparison.OrdinalIgnoreCase)) return true;
            }
            catch (InvalidDataException) { }
            pos = end + 9;
        }
        return false;
    }

    private static string JoinStrings(string content)
    {
        var sb = new StringBuilder();
        int depth = 0;
        foreach (var c in content)
        {
            if (c == '(') { if (depth++ == 0) continue; }
            else if (c == ')') { if (--depth == 0) continue; if (depth < 0) depth = 0; }
            if (depth > 0) sb.Append(c);
        }
        return sb.ToString();
    }
}
