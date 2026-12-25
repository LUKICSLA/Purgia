using System.Text.RegularExpressions;
using Purgia.Core.IO;

namespace Purgia.Core.Analysis;

public static partial class PdfMetadata
{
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
