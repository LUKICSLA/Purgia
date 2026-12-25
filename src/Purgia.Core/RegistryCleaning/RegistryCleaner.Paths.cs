using System.Text.RegularExpressions;

namespace Purgia.Core.RegistryCleaning;

public static partial class RegistryCleaner
{
    private static readonly string[] ExecutableExts = { ".exe", ".dll", ".com", ".bat", ".cmd", ".msc", ".cpl", ".scr", ".ocx", ".sys", ".lnk", ".ico", ".chm", ".hlp" };
    private static readonly Regex AbsoluteWinPath = new(@"^[A-Za-z]:[\\/]", RegexOptions.Compiled);

    /// <summary>File path from a command line, or null if not absolute local</summary>
    public static string? ExtractPath(string? command)
    {
        if (string.IsNullOrWhiteSpace(command)) return null;
        var s = Environment.ExpandEnvironmentVariables(command).Trim().TrimStart('@');

        string candidate;
        if (s.StartsWith('"'))
        {
            int end = s.IndexOf('"', 1);
            candidate = end > 1 ? s.Substring(1, end - 1) : s.Trim('"');
        }
        else
        {
            candidate = s;
            int best = -1;
            foreach (var ext in ExecutableExts)
            {
                int i = 0;
                while ((i = s.IndexOf(ext, i, StringComparison.OrdinalIgnoreCase)) >= 0)
                {
                    int after = i + ext.Length;
                    if (after == s.Length || s[after] is ' ' or ',' or '\t')
                    {
                        if (best < 0 || after < best) best = after;
                        break;
                    }
                    i = after;
                }
            }
            if (best > 0) candidate = s[..best];
            else if (s.Contains(' ')) return null; // ambiguous - better nothing
            else candidate = s;
        }

        candidate = candidate.Trim().TrimEnd(',');
        return AbsoluteWinPath.IsMatch(candidate) ? candidate : null;
    }

    /// <summary>MUICache value -> exe path</summary>
    public static string? MuiCacheValueToPath(string valueName)
    {
        foreach (var suffix in new[] { ".FriendlyAppName", ".ApplicationCompany" })
            if (valueName.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
            {
                var p = valueName[..^suffix.Length];
                return AbsoluteWinPath.IsMatch(p) ? p : null;
            }
        return null;
    }

    /// <summary>Connected local fixed drive</summary>
    private static bool IsVerifiableLocation(string path)
    {
        if (!AbsoluteWinPath.IsMatch(path)) return false;
        try
        {
            var root = path[..3];
            var di = new DriveInfo(root);
            return di.DriveType == DriveType.Fixed && di.IsReady;
        }
        catch { return false; }
    }

    private static bool IsMissingFile(string? path) => path is not null && IsProvablyMissing(path);
    private static bool IsMissingDirectory(string? path) => path is not null && IsProvablyMissing(path);

    /// <summary>Where a 32-bit program finds the same path: Windows shows it other folders under the names System32 and %ProgramFiles%</summary>
    internal static string? As32BitProgram(string path, string windows, string programFiles, string programFilesX86)
    {
        static string? Moved(string path, string from, string to) =>
            from.Length > 0 && to.Length > 0 && path.StartsWith(from + "\\", StringComparison.OrdinalIgnoreCase) ? to + path[from.Length..] : null;
        return Moved(path, windows + @"\System32", windows + @"\SysWOW64") ?? Moved(path, programFiles, programFilesX86);
    }

    /// <summary>True only if provably missing (File.Exists is false on access denied too)</summary>
    private static bool IsProvablyMissing(string path)
    {
        if (!IsVerifiableLocation(path)) return false;
        try
        {
            path = Path.GetFullPath(path).TrimEnd('\\');
            if (File.Exists(path) || Directory.Exists(path)) return false;
            if (As32BitProgram(path, Environment.GetFolderPath(Environment.SpecialFolder.Windows), Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                    Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86)) is { } other && (File.Exists(other) || Directory.Exists(other))) return false;

            var parent = Path.GetDirectoryName(path);
            while (parent is not null && !Directory.Exists(parent)) parent = Path.GetDirectoryName(parent);
            if (parent is null) return false;

            var next = path[parent.Length..].TrimStart('\\').Split('\\')[0];
            if (next.Length == 0 || next.IndexOfAny(new[] { '*', '?' }) >= 0) return false;
            return !Directory.EnumerateFileSystemEntries(parent, next).Any();
        }
        catch
        {
            return false; // inaccessible -> unverifiable -> do not report
        }
    }
}
