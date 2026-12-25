using System.Text;
using System.Text.RegularExpressions;
using Purgia.Core.IO;

namespace Purgia.Core.SystemTools;

/// <summary>Finds and removes what a program leaves behind after its uninstaller ran</summary>
public static partial class Leftovers
{
    // names too general to match a folder or key by themselves
    private static readonly HashSet<string> Generic = new(StringComparer.Ordinal)
    {
        "microsoft", "windows", "common", "commonfiles", "programs", "program", "temp", "tmp", "cache", "caches", "data", "packages", "package",
        "app", "apps", "application", "applications", "setup", "install", "installer", "update", "updates", "updater", "tools", "tool", "bin",
        "google", "intel", "nvidia", "amd", "adobe", "apple", "mozilla", "oracle", "java", "python", "steam", "games", "game", "software",
        "users", "user", "default", "public", "system", "shared", "logs", "log", "config", "settings", "plugins", "driver", "drivers",
        "inc", "llc", "ltd", "corporation", "corp", "company", "team", "studio", "studios", "client", "service", "services", "helper",
    };

    private static readonly HashSet<string> RegistrySkip = new(StringComparer.OrdinalIgnoreCase)
    {
        "Microsoft", "Classes", "Policies", "Wow6432Node", "Clients", "RegisteredApplications", "ODBC", "Windows", "Intel", "WOW6432Node",
    };

    private static readonly Regex Version = new(@"\b[vV]?\d+([._]\d+)+[a-z]?\b|\b\d{4}\b", RegexOptions.Compiled);
    private static readonly Regex Noise = new(@"\((.*?)\)|\[(.*?)\]|\b(x64|x86|amd64|arm64|64-bit|32-bit|64bit|32bit|win64|win32|en-us|version)\b",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex CompanySuffix = new(@"[,.]?\s+(inc|llc|ltd|limited|gmbh|ag|s\.?r\.?o|a\.?s|corp|corporation|co|company|b\.?v|s\.?a|oy|ab)\.?$",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    /// <summary>Lower-case letters and digits only: "7-Zip 23.01 (x64)" -> "7zip2301x64"</summary>
    public static string Normalize(string s)
    {
        var sb = new StringBuilder(s.Length);
        foreach (var c in s) if (char.IsLetterOrDigit(c)) sb.Append(char.ToLowerInvariant(c));
        return sb.ToString();
    }

    /// <summary>Name without version, architecture and bracketed parts: "7-Zip 23.01 (x64)" -> "7-Zip"</summary>
    public static string CleanName(string name)
    {
        var s = Noise.Replace(name, " ");
        s = Version.Replace(s, " ");
        s = Regex.Replace(s, @"\s+", " ").Trim(' ', '-', '_', '.', ',');
        return s.Length == 0 ? name.Trim() : s;
    }

    public static string CleanPublisher(string publisher)
    {
        var s = publisher.Trim();
        for (int i = 0; i < 2; i++) s = CompanySuffix.Replace(s, "").Trim(' ', ',', '.');
        return s;
    }

    public static bool IsGeneric(string normalized) => normalized.Length < 3 || Generic.Contains(normalized) || normalized.All(char.IsDigit);

    /// <summary>Normalized names a folder or key of the program can have</summary>
    public static List<string> NameKeys(string name, string publisher)
    {
        var keys = new List<string>();
        void Add(string s) { var n = Normalize(s); if (!IsGeneric(n) && !keys.Contains(n)) keys.Add(n); }
        var clean = CleanName(name);
        Add(clean);
        var pub = CleanPublisher(publisher);
        // "Mozilla Firefox" by Mozilla -> also "Firefox"
        foreach (var p in new[] { pub, pub.Split(' ')[0] })
            if (p.Length > 0 && clean.StartsWith(p + " ", StringComparison.OrdinalIgnoreCase))
                Add(clean[(p.Length + 1)..]);
        Add(name);
        return keys;
    }

    public static string PublisherKey(string publisher)
    {
        var n = Normalize(CleanPublisher(publisher));
        return IsGeneric(n) ? "" : n;
    }

    /// <summary>Tracking records everything that appeared while the installer ran, also an update of another program;
    /// only what is named like the program or its publisher is surely its own</summary>
    public static LeftoverConfidence TraceConfidence(LeftoverTarget t, string path, string? valueName = null)
    {
        if (t.InstallLocation.Length > 0 && PathSafety.IsSameOrUnder(path, t.InstallLocation)) return LeftoverConfidence.High;
        var keys = NameKeys(t.Name, t.Publisher);
        keys.AddRange(keys.Select(k => k.TrimEnd('0', '1', '2', '3', '4', '5', '6', '7', '8', '9')).Where(k => !IsGeneric(k)).ToList()); // "Painter 5" -> Painter
        if (PublisherKey(t.Publisher) is { Length: > 0 } publisher) keys.Add(publisher);
        var names = path.Split('\\', '/').TakeLast(2).Append(valueName ?? "").Select(Normalize);
        return names.Any(n => keys.Any(k => n == k || k.Length >= 4 && n.Contains(k))) ? LeftoverConfidence.High : LeftoverConfidence.Medium;
    }

    private static string TraceReason(LeftoverConfidence c) => c == LeftoverConfidence.High
        ? "Created by the installation (tracked)" : "Appeared during the installation (tracked), may belong to another program";

    private static Leftover Traced(LeftoverTarget t, TraceItem item)
    {
        var c = TraceConfidence(t, item.Path, item.ValueName);
        return new Leftover { Kind = item.Kind, Path = item.Path, ValueName = item.ValueName, Confidence = c, Reason = TraceReason(c) };
    }
}
