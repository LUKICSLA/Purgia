using System.Text;

namespace Purgia.Core.Recovery;

/// <summary>Shows the start of a file as text, or as bytes when it is none</summary>
public static class TextPreview
{
    private const int MaxChars = 20_000;

    private static readonly HashSet<string> TextExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        "txt", "csv", "log", "md", "xml", "json", "ini", "cfg", "html", "htm", "css", "js", "ts", "cs", "py", "sql", "ps1", "bat", "yml", "yaml", "reg", "rtf", "sqf", "hpp", "cpp", "h",
    };

    public static bool IsText(string extension, byte[] data) => TextExtensions.Contains(extension) || LooksLikeText(data);

    private static bool LooksLikeText(byte[] data)
    {
        if (data.Length == 0) return false;
        if (Utf16(data) is not null) return true;
        int n = Math.Min(data.Length, 4096), bad = 0;
        for (int i = 0; i < n; i++)
        {
            byte b = data[i];
            if (b == 0) return false;
            if (b < 0x09 || (b > 0x0D && b < 0x20)) bad++;
        }
        return bad * 20 < n;
    }

    public static string Decode(byte[] data)
    {
        var text = Utf16(data) is { } utf16 ? utf16.GetString(data, 2, data.Length - 2) : Encoding.UTF8.GetString(data);
        return text.Length > MaxChars ? text[..MaxChars] + "\n…" : text;
    }

    /// <summary>By the byte order mark</summary>
    private static Encoding? Utf16(byte[] data) => data switch
    {
        [0xFF, 0xFE, ..] => Encoding.Unicode,
        [0xFE, 0xFF, ..] => Encoding.BigEndianUnicode,
        _ => null,
    };

    /// <summary>Offset, 16 bytes in hexadecimal and as characters on every line</summary>
    public static string HexDump(byte[] data, int max)
    {
        var sb = new StringBuilder();
        int n = Math.Min(max, data.Length);
        for (int off = 0; off < n; off += 16)
        {
            sb.Append(off.ToString("X6")).Append("  ");
            for (int i = 0; i < 16; i++) sb.Append(off + i < n ? data[off + i].ToString("X2") + " " : "   ");
            sb.Append(' ');
            for (int i = 0; i < 16 && off + i < n; i++) { byte b = data[off + i]; sb.Append(b is >= 0x20 and < 0x7F ? (char)b : '.'); }
            sb.Append('\n');
        }
        return sb.ToString();
    }
}
