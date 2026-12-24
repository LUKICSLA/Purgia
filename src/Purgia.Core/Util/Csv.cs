using System.Text;

namespace Purgia.Core.Util;

/// <summary>CSV files Excel opens as they are: semicolons, UTF-8 with BOM</summary>
public static class Csv
{
    /// <summary>One value; quoted only when it has to be</summary>
    public static string Quote(string? value)
    {
        var s = value ?? "";
        return s.AsSpan().IndexOfAny(";\"\n\r") >= 0 ? "\"" + s.Replace("\"", "\"\"") + "\"" : s;
    }

    public static string Line(IEnumerable<string?> values) => string.Join(';', values.Select(Quote));

    public static void Write(string file, IEnumerable<string?> header, IEnumerable<IEnumerable<string?>> rows)
    {
        var sb = new StringBuilder(Line(header)).Append("\r\n");
        foreach (var r in rows) sb.Append(Line(r)).Append("\r\n");
        File.WriteAllText(file, sb.ToString(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
    }
}
