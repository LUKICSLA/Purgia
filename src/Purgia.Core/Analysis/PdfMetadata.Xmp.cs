using System.IO.Compression;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace Purgia.Core.Analysis;

public static partial class PdfMetadata
{
    private static List<MetaField> XmpFields(string raw)
    {
        var list = new List<MetaField>();
        foreach (var (start, length) in XmpPackets(raw))
        {
            XDocument doc;
            try { doc = XDocument.Parse(raw.Substring(start, length)); }
            catch (System.Xml.XmlException) { continue; }
            void Add(string local, string label, bool personal)
            {
                foreach (var el in doc.Descendants().Where(x => x.Name.LocalName == local))
                {
                    var v = string.Join(", ", el.DescendantsAndSelf().Where(x => !x.HasElements).Select(x => x.Value.Trim()).Where(x => x.Length > 0));
                    if (v.Length > 0) list.Add(new MetaField(label, v, personal));
                }
                foreach (var at in doc.Descendants().Attributes().Where(a => a.Name.LocalName == local && a.Value.Trim().Length > 0))
                    list.Add(new MetaField(label, at.Value.Trim(), personal));
            }
            Add("creator", "Author (XMP)", true);
            Add("title", "Title (XMP)", false);
            Add("CreatorTool", "Created with (XMP)", false);
            Add("Producer", "PDF made by (XMP)", false);
            Add("Keywords", "Keywords (XMP)", true);
            Add("AuthorsPosition", "Author position (XMP)", true);
            Add("rights", "Rights (XMP)", true);
            if (doc.Descendants().Any(x => x.Name.LocalName == "History")) list.Add(new MetaField("Edit history (XMP)", "yes", true));
        }
        return list;
    }

    /// <summary>Compressed metadata streams: place of the compressed bytes and what is inside</summary>
    /// <param name="unreadable">There is one with a filter Purgia does not know</param>
    private static List<(int Start, int Length, byte[] Content)> PackedXmp(byte[] d, string raw, out bool unreadable)
    {
        unreadable = false;
        var list = new List<(int, int, byte[])>();
        long unpackedSize = 0;
        foreach (Match type in Regex.Matches(raw, @"/Type\s*/Metadata\b"))
        {
            // the innermost dictionary around it; one that ends before belongs to another value
            int open = type.Index, close = -1;
            while (open > 0 && type.Index - open < 2000 && (open = raw.LastIndexOf("<<", open - 1, StringComparison.Ordinal)) >= 0)
                if ((close = MatchingClose(raw, open)) > type.Index) break;
            if (open < 0 || close <= type.Index) continue;
            var dict = raw.Substring(open, close - open);
            if (!dict.Contains("/Filter", StringComparison.Ordinal)) continue; // read as plain text
            var start = StreamStart.Match(raw, close + 2);
            int end = start.Success ? raw.IndexOf("endstream", start.Index + start.Length, StringComparison.Ordinal) : -1;
            if (end < 0) continue;
            int from = start.Index + start.Length;
            if (Regex.IsMatch(dict, @"/Filter\s*(/FlateDecode|\[\s*/FlateDecode\s*\])") && unpackedSize < MaxUnpackedTotal && Inflate(d, from, end - from) is { } content && XmpPackets(Raw(content)).Any())
            {
                list.Add((from, end - from, content));
                unpackedSize += content.Length;
            }
            else unreadable = true;
        }
        return list;
    }

    private const long MaxUnpackedTotal = 256L << 20; // of all streams of one file

    private static readonly Regex StreamStart = new(@"\G\s*stream\r?\n", RegexOptions.Compiled);

    private static byte[]? Inflate(byte[] d, int start, int length)
    {
        try
        {
            using var z = new ZLibStream(new MemoryStream(d, start, length), CompressionMode.Decompress);
            return DocumentMetadata.ReadLimited(z);
        }
        catch (InvalidDataException) { return null; }
    }

    /// <summary>Blanks a compressed packet and writes it back into the same place; the rest is filled, readers stop at the end of the compressed data</summary>
    private static bool CleanPacked(byte[] d, (int Start, int Length, byte[] Content) x)
    {
        var text = Raw(x.Content);
        int changed = 0;
        foreach (var (start, length) in XmpPackets(text)) changed += BlankXmp(x.Content, text, start, length);
        if (changed == 0) return false;
        using var ms = new MemoryStream();
        using (var z = new ZLibStream(ms, CompressionLevel.SmallestSize, leaveOpen: true)) z.Write(x.Content);
        int room = x.Length - 2; // a line end belongs in front of "endstream"
        if (ms.Length > room) return false;
        ms.ToArray().CopyTo(d, x.Start);
        d.AsSpan(x.Start + (int)ms.Length, room - (int)ms.Length).Fill((byte)'\n');
        return true;
    }

    private static IEnumerable<(int Start, int Length)> XmpPackets(string raw)
    {
        // the wrapper is optional: some programs write only the inner part
        string[] names = ["x:xmpmeta", "rdf:RDF"];
        int[] next = [0, 0];
        for (int pos = 0; ;)
        {
            for (int i = 0; i < names.Length; i++)
                if (next[i] >= 0 && (pos == 0 || next[i] < pos)) next[i] = raw.IndexOf("<" + names[i], pos, StringComparison.Ordinal);
            int first = next[0] >= 0 && (next[1] < 0 || next[0] < next[1]) ? 0 : 1;
            int start = next[first];
            if (start < 0) yield break;
            string close = $"</{names[first]}>";
            int end = raw.IndexOf(close, start, StringComparison.Ordinal);
            if (end < 0) { next[first] = -1; if (pos == 0) pos = start; continue; } // cut off
            pos = end + close.Length;
            yield return (start, pos - start);
        }
    }
}
