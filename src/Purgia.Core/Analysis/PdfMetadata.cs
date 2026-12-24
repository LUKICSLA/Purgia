using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Purgia.Core.IO;

namespace Purgia.Core.Analysis;

/// <summary>PDF document information (Info dictionary and XMP); cleaned in place without moving a byte, so the file structure stays valid</summary>
public static class PdfMetadata
{
    private static readonly Regex InfoRef = new(@"/Info\s+(\d{1,9})\s+(\d+)\s+R", RegexOptions.Compiled);
    private static readonly Regex InfoKey = new(@"/(Author|Creator|Producer|Title|Subject|Keywords|CreationDate|ModDate|Company|Manager|SourceModified|Trapped)\b", RegexOptions.Compiled);
    private static readonly Regex Reference = new(@"\G\s*(\d+)\s+\d+\s+R\b", RegexOptions.Compiled);
    private static readonly string[] PersonalKeys = { "Author", "Company", "Manager", "Keywords", "Subject", "SourceModified" };

    /// <summary>Latin-1 view of the bytes: one char per byte, so string offsets are file offsets</summary>
    private static string Raw(byte[] d) => Encoding.Latin1.GetString(d);

    public static void Inspect(string path, DocMeta m)
    {
        var d = File.ReadAllBytes(path);
        var raw = Raw(d);
        if (!raw.StartsWith("%PDF", StringComparison.Ordinal)) { m.Error = "Not a PDF file."; m.CanClean = false; return; }
        bool encrypted = Regex.IsMatch(raw, @"/Encrypt\s+\d+\s+\d+\s+R");
        if (encrypted) m.Warnings.Add("Encrypted - the document information cannot be read or cleaned");

        var seen = new HashSet<string>();
        foreach (var (key, value) in InfoEntries(d, raw, out bool compressed))
        {
            if (encrypted || value.Length == 0) continue;
            if (!seen.Add(key + "|" + value)) continue;
            var label = key switch { "CreationDate" => "Created", "ModDate" => "Modified", "Creator" => "Created with", "Producer" => "PDF made by", _ => key };
            m.Fields.Add(new MetaField(label, key.EndsWith("Date") ? PdfDate(value) : value, PersonalKeys.Contains(key)));
            if (compressed && !m.Warnings.Contains(CompressedNote)) m.Warnings.Add(CompressedNote);
        }
        var packed = PackedXmp(d, raw, out bool unreadable);
        if (unreadable && !encrypted) m.Warnings.Add("Contains metadata Purgia cannot read or clean");
        foreach (var f in XmpFields(raw).Concat(packed.SelectMany(x => XmpFields(Raw(x.Content)))))
            if (!m.Fields.Any(x => x.Value == f.Value)) m.Fields.Add(f);

        int eofs = Regex.Matches(raw, "%%EOF").Count;
        if (eofs > 1) m.Warnings.Add($"Saved {eofs} times - earlier versions of the document may still be inside the file");
        if (raw.Contains("/JavaScript", StringComparison.Ordinal) || Regex.IsMatch(raw, @"/JS\s*[\(<\d]")) m.Warnings.Add("Contains JavaScript");
        if (raw.Contains("/EmbeddedFile", StringComparison.Ordinal)) m.Warnings.Add("Contains attached files - they keep their own metadata");
        if (encrypted) m.CanClean = false;
    }

    private const string CompressedNote = "Part of the information is in a compressed object stream - it is shown but cannot be cleaned in place";

    /// <summary>Key/value pairs of every Info dictionary the trailers point to (also older revisions)</summary>
    private static List<(string Key, string Value)> InfoEntries(byte[] d, string raw, out bool fromCompressed)
    {
        fromCompressed = false;
        var result = new List<(string, string)>();
        foreach (var obj in InfoObjects(raw))
        {
            var dict = FindObjectDict(raw, obj);
            var inner = dict is null ? FindInObjectStreams(d, raw, obj) : null;
            if (inner is not null) fromCompressed = true;
            var text = dict is { } r ? raw.Substring(r.Start, r.Length) : inner;
            if (text is null) continue;
            result.AddRange(ParseDict(text));
            // the value can be an object of its own: "/Author 2 0 R"
            foreach (var (key, number) in References(text))
            {
                if (FindStrings(raw, number).LastOrDefault() is { Length: > 0 } s) result.Add((key, Decode(raw, s.Start, s.Length)));
                else if (FindInObjectStreams(d, raw, number)?.Trim() is { Length: > 1 } v && v[0] is '(' or '<')
                {
                    result.Add((key, Decode(v, 0, StringLength(v, 0))));
                    fromCompressed = true;
                }
            }
        }
        return result;
    }

    private static IEnumerable<(string Key, int Number)> References(string dict)
    {
        foreach (Match k in InfoKey.Matches(dict))
            if (Reference.Match(dict, k.Index + k.Length) is { Success: true } r && int.TryParse(r.Groups[1].Value, out int number))
                yield return (k.Groups[1].Value, number);
    }

    /// <summary>Places of "N G obj (text)" or "N G obj &lt;hex&gt;", brackets included; every revision</summary>
    private static List<(int Start, int Length)> FindStrings(string raw, int number)
    {
        var list = new List<(int, int)>();
        foreach (Match om in Regex.Matches(raw, $@"(?<![0-9A-Za-z]){number}\s+\d+\s+obj\s*(?=\(|<(?!<))"))
            if (StringLength(raw, om.Index + om.Length) is > 0 and var length) list.Add((om.Index + om.Length, length));
        return list;
    }

    /// <summary>Length of the string that starts here with "(" or "&lt;"</summary>
    private static int StringLength(string s, int at)
    {
        int end = s[at] == '(' ? SkipLiteral(s, at) : s.IndexOf('>', at);
        return end > at ? end - at + 1 : 0;
    }

    private static string Decode(string s, int start, int length) => length < 2 ? ""
        : s[start] == '(' ? DecodeLiteral(s.Substring(start + 1, length - 2)) : DecodeHex(s.Substring(start + 1, length - 2));

    private static IEnumerable<int> InfoObjects(string raw) => InfoRef.Matches(raw).Select(x => int.Parse(x.Groups[1].Value)).Distinct();

    /// <summary>Position of "&lt;&lt; ... &gt;&gt;" of an uncompressed "N G obj" (the last definition wins, as in incremental updates - but all are returned for cleaning)</summary>
    private static (int Start, int Length)? FindObjectDict(string raw, int number) => FindObjectDicts(raw, number).LastOrDefault() is { Length: > 0 } x ? x : null;

    private static List<(int Start, int Length)> FindObjectDicts(string raw, int number)
    {
        var list = new List<(int, int)>();
        foreach (Match om in Regex.Matches(raw, $@"(?<![0-9A-Za-z]){number}\s+\d+\s+obj\b"))
        {
            int open = raw.IndexOf("<<", om.Index + om.Length, StringComparison.Ordinal);
            if (open < 0 || open - (om.Index + om.Length) > 20) continue;
            int end = MatchingClose(raw, open);
            if (end > open) list.Add((open, end - open + 2));
        }
        return list;
    }

    /// <summary>Index of the "&gt;&gt;" closing the dictionary that opens at <paramref name="open"/>, strings skipped</summary>
    private static int MatchingClose(string s, int open)
    {
        int depth = 0;
        for (int i = open; i < s.Length - 1; i++)
        {
            char c = s[i];
            if (c == '(') { i = SkipLiteral(s, i); continue; }
            if (c == '<' && s[i + 1] == '<') { depth++; i++; continue; }
            if (c == '>' && s[i + 1] == '>') { depth--; if (depth == 0) return i; i++; continue; }
            if (i - open > 1_000_000) return -1;
        }
        return -1;
    }

    private static int SkipLiteral(string s, int i)
    {
        int depth = 0;
        for (; i < s.Length; i++)
        {
            char c = s[i];
            if (c == '\\') { i++; continue; }
            if (c == '(') depth++;
            else if (c == ')' && --depth == 0) return i;
        }
        return s.Length - 1;
    }

    private static IEnumerable<(string Key, string Value)> ParseDict(string dict)
    {
        foreach (Match k in InfoKey.Matches(dict))
        {
            int i = k.Index + k.Length;
            while (i < dict.Length && char.IsWhiteSpace(dict[i])) i++;
            if (i >= dict.Length) continue;
            if (dict[i] == '(') { int end = SkipLiteral(dict, i); yield return (k.Groups[1].Value, DecodeLiteral(dict.Substring(i + 1, end - i - 1))); }
            else if (dict[i] == '<' && i + 1 < dict.Length && dict[i + 1] != '<')
            {
                int end = dict.IndexOf('>', i);
                if (end > i) yield return (k.Groups[1].Value, DecodeHex(dict.Substring(i + 1, end - i - 1)));
            }
        }
    }

    public static string DecodeLiteral(string s)
    {
        var bytes = new List<byte>();
        for (int i = 0; i < s.Length; i++)
        {
            char c = s[i];
            if (c != '\\') { bytes.Add((byte)c); continue; }
            if (++i >= s.Length) break;
            c = s[i];
            switch (c)
            {
                case 'n': bytes.Add(10); break;
                case 'r': bytes.Add(13); break;
                case 't': bytes.Add(9); break;
                case 'b': bytes.Add(8); break;
                case 'f': bytes.Add(12); break;
                case '\r': if (i + 1 < s.Length && s[i + 1] == '\n') i++; break;
                case '\n': break;
                default:
                    if (c is >= '0' and <= '7')
                    {
                        int v = 0, n = 0;
                        while (n < 3 && i < s.Length && s[i] is >= '0' and <= '7') { v = v * 8 + (s[i] - '0'); i++; n++; }
                        i--;
                        bytes.Add((byte)v);
                    }
                    else bytes.Add((byte)c);
                    break;
            }
        }
        return Text(bytes.ToArray());
    }

    public static string DecodeHex(string hex)
    {
        hex = new string(hex.Where(Uri.IsHexDigit).ToArray());
        if (hex.Length % 2 == 1) hex += "0";
        return Text(Convert.FromHexString(hex));
    }

    private static string Text(byte[] b)
    {
        if (b.Length >= 2 && b[0] == 0xFE && b[1] == 0xFF) return Encoding.BigEndianUnicode.GetString(b, 2, b.Length - 2).Trim('\0').Trim();
        if (b.Length >= 3 && b[0] == 0xEF && b[1] == 0xBB && b[2] == 0xBF) return Encoding.UTF8.GetString(b, 3, b.Length - 3).Trim();
        return Encoding.Latin1.GetString(b).Trim('\0').Trim();
    }

    /// <summary>"D:20240131120000+01'00'" -> "2024-01-31 12:00"</summary>
    public static string PdfDate(string v)
    {
        var m = Regex.Match(v, @"D:(\d{4})(\d{2})?(\d{2})?(\d{2})?(\d{2})?");
        if (!m.Success) return v;
        string G(int i, string def) => m.Groups[i].Success ? m.Groups[i].Value : def;
        return $"{G(1, "")}-{G(2, "01")}-{G(3, "01")}" + (m.Groups[4].Success ? $" {G(4, "00")}:{G(5, "00")}" : "");
    }

    /// <summary>Uncompressed object streams are rare; compressed ones are inflated to find an object inside; returns its text</summary>
    private static string? FindInObjectStreams(byte[] d, string raw, int number)
    {
        long unpackedSize = 0;
        foreach (Match sm in Regex.Matches(raw, @"/Type\s*/ObjStm"))
        {
            if (unpackedSize > MaxUnpackedTotal) return null;
            int dictStart = raw.LastIndexOf("<<", sm.Index, Math.Min(sm.Index, 2000), StringComparison.Ordinal);
            if (dictStart < 0) continue;
            int dictEnd = MatchingClose(raw, dictStart);
            if (dictEnd < 0) continue;
            var dict = raw.Substring(dictStart, dictEnd - dictStart + 2);
            var first = Regex.Match(dict, @"/First\s+(\d{1,9})\b");
            var n = Regex.Match(dict, @"/N\s+(\d+)");
            if (!first.Success || !n.Success || !dict.Contains("/FlateDecode", StringComparison.Ordinal)) continue;
            int s = raw.IndexOf("stream", dictEnd, StringComparison.Ordinal);
            if (s < 0) continue;
            s += 6;
            if (s < raw.Length && raw[s] == '\r') s++;
            if (s < raw.Length && raw[s] == '\n') s++;
            int e = raw.IndexOf("endstream", s, StringComparison.Ordinal);
            if (e < 0) continue;
            if (Inflate(d, s, e - s) is not { } unpacked)
            {
                unpackedSize += e - s;
                continue;
            }
            unpackedSize += unpacked.Length;
            var data = Raw(unpacked);
            var head = data[..Math.Min(data.Length, int.Parse(first.Groups[1].Value))].Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            for (int i = 0; i + 1 < head.Length; i += 2)
                if (int.TryParse(head[i], out int num) && num == number && int.TryParse(head[i + 1], out int off))
                {
                    int at = int.Parse(first.Groups[1].Value) + off;
                    if (at >= data.Length) return null;
                    int open = data.IndexOf("<<", at, StringComparison.Ordinal);
                    if (open < 0 || data[at..open].Trim().Length > 0) return data[at..]; // a string, not a dictionary
                    int close = MatchingClose(data, open);
                    if (close > open) return data.Substring(open, close - open + 2);
                }
        }
        return null;
    }

    // ------------------------------------------------------------------ XMP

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
        int pos = 0;
        while ((pos = raw.IndexOf("<x:xmpmeta", pos, StringComparison.Ordinal)) >= 0)
        {
            int end = raw.IndexOf("</x:xmpmeta>", pos, StringComparison.Ordinal);
            if (end < 0) yield break;
            end += "</x:xmpmeta>".Length;
            yield return (pos, end - pos);
            pos = end;
        }
    }

    // ------------------------------------------------------------------ cleaning (same length, in place)

    public static (bool, string?) Clean(string path)
    {
        var d = File.ReadAllBytes(path);
        var raw = Raw(d);
        if (Regex.IsMatch(raw, @"/Encrypt\s+\d+\s+\d+\s+R")) return (false, "The PDF is encrypted.");
        int changed = 0;
        bool compressedLeft = false;

        // every revision of every Info dictionary: values replaced by blanks of the same length
        foreach (var obj in InfoObjects(raw))
        {
            var dicts = FindObjectDicts(raw, obj);
            if (dicts.Count == 0 && FindInObjectStreams(d, raw, obj) is not null) compressedLeft = true;
            foreach (var (start, length) in dicts)
            {
                changed += BlankDictValues(d, raw, start, length);
                foreach (var (key, number) in References(raw.Substring(start, length)))
                {
                    if (key == "Trapped") continue;
                    var strings = FindStrings(raw, number);
                    if (strings.Count == 0 && FindInObjectStreams(d, raw, number) is not null) compressedLeft = true;
                    foreach (var (at, size) in strings) changed += BlankString(d, raw, at, size);
                }
            }
        }
        // XMP packets: text and attribute values blanked (PDF/A identification kept)
        foreach (var (start, length) in XmpPackets(raw)) changed += BlankXmp(d, raw, start, length);

        var packed = PackedXmp(d, raw, out bool unreadable);
        foreach (var x in packed)
        {
            bool personal = XmpFields(Raw(x.Content)).Count > 0; // before it is blanked
            if (CleanPacked(d, x)) changed++;
            else if (personal) compressedLeft = true;
        }
        if (unreadable) compressedLeft = true;

        if (changed == 0) return (false, compressedLeft ? CompressedNote : null);
        SafeReplace.Write(path, d);
        return (true, compressedLeft ? CompressedNote : null);
    }

    private static int BlankDictValues(byte[] d, string raw, int start, int length)
    {
        int n = 0;
        var dict = raw.Substring(start, length);
        foreach (Match k in InfoKey.Matches(dict))
        {
            if (k.Groups[1].Value == "Trapped") continue;
            int i = k.Index + k.Length;
            while (i < dict.Length && char.IsWhiteSpace(dict[i])) i++;
            if (i >= dict.Length) continue;
            if (dict[i] == '(' || dict[i] == '<' && i + 1 < dict.Length && dict[i + 1] != '<') n += BlankString(d, raw, start + i, StringLength(dict, i));
        }
        return n;
    }

    /// <summary>Overwrites "(text)" or "&lt;hex&gt;" with spaces of the same length; 1 = there was something</summary>
    private static int BlankString(byte[] d, string raw, int start, int length)
    {
        if (length <= 2 || d.AsSpan(start + 1, length - 2).IndexOfAnyExcept((byte)' ') < 0) return 0;
        bool hex = raw[start] == '<';
        // hex of spaces ("20") keeps the length and stays a valid string
        for (int j = 1; j < length - 1; j++)
            if (!hex) d[start + j] = (byte)' ';
            else if (Uri.IsHexDigit(raw[start + j])) d[start + j] = (byte)(j % 2 == 1 ? '2' : '0');
        return 1;
    }

    private static readonly Regex XmpText = new(@">([^<]*)<", RegexOptions.Compiled);
    private static readonly Regex XmpAttr = new(@"\s([A-Za-z][\w.\-]*:[\w.\-]+)\s*=\s*(""[^""]*""|'[^']*')", RegexOptions.Compiled);

    private static int BlankXmp(byte[] d, string raw, int start, int length)
    {
        int n = 0;
        var packet = raw.Substring(start, length);
        foreach (Match t in XmpText.Matches(packet))
        {
            var g = t.Groups[1];
            if (g.Value.Trim().Length == 0) continue;
            // PDF/A and PDF/UA identification stays, otherwise the file would no longer claim its standard
            var before = packet[..t.Index];
            int lt = before.LastIndexOf('<');
            var tag = lt >= 0 ? before[lt..] : "";
            if (tag.StartsWith("<pdfa", StringComparison.Ordinal) || tag.StartsWith("<pdfuaid:", StringComparison.Ordinal)) continue;
            for (int j = 0; j < g.Length; j++) d[start + g.Index + j] = (byte)' ';
            n++;
        }
        foreach (Match a in XmpAttr.Matches(packet))
        {
            var name = a.Groups[1].Value;
            if (name.StartsWith("xmlns:", StringComparison.Ordinal) || name.StartsWith("xml:", StringComparison.Ordinal) || name.StartsWith("rdf:", StringComparison.Ordinal)
                || name.StartsWith("pdfa", StringComparison.Ordinal) || name.StartsWith("pdfuaid:", StringComparison.Ordinal) || name.StartsWith("x:", StringComparison.Ordinal)) continue;
            var v = a.Groups[2];
            if (v.Length <= 2) continue;
            for (int j = 1; j < v.Length - 1; j++) d[start + v.Index + j] = (byte)' ';
            n++;
        }
        return n;
    }
}
