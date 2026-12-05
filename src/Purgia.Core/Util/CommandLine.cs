namespace Purgia.Core.Util;

public static class CommandLine
{
    private static readonly string[] Exts = { ".exe", ".com", ".bat", ".cmd", ".msc", ".lnk" };

    /// <summary>Splits a registry command into file and arguments</summary>
    public static (string File, string Args) Split(string command)
    {
        var s = Environment.ExpandEnvironmentVariables(command ?? "").Trim();
        if (s.Length == 0) return ("", "");

        if (s[0] == '"')
        {
            int end = s.IndexOf('"', 1);
            if (end > 0) return (s[1..end], s[(end + 1)..].Trim());
            return (s.Trim('"'), "");
        }

        int best = -1;
        foreach (var ext in Exts)
        {
            int i = s.IndexOf(ext, StringComparison.OrdinalIgnoreCase);
            while (i >= 0)
            {
                int after = i + ext.Length;
                if (after == s.Length || s[after] == ' ')
                {
                    if (best < 0 || after < best) best = after;
                    break;
                }
                i = s.IndexOf(ext, after, StringComparison.OrdinalIgnoreCase);
            }
        }
        if (best > 0) return (s[..best], s[best..].Trim());

        int sp = s.IndexOf(' ');
        return sp > 0 ? (s[..sp], s[(sp + 1)..].Trim()) : (s, "");
    }
}
