using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Purgia.Core.IO;
using Purgia.Core.Util;

namespace Purgia.Core.Analysis;

public enum TidyReason { InstallerOfInstalledApp, AlreadyExtracted, DownloadedTwice, UnfinishedDownload }

/// <summary>A download that is safe to remove, with the reason</summary>
public sealed record TidyItem(string Path, long Size, DateTime LastWriteUtc, TidyReason Reason, string Detail);

/// <summary>Finds downloads that are no longer needed: installers of programs already installed, archives already extracted, files downloaded twice, unfinished downloads</summary>
public static partial class DownloadsTidy
{
    private static readonly HashSet<string> Stop = new(StringComparer.OrdinalIgnoreCase)
    {
        "setup", "installer", "install", "x64", "x86", "amd64", "arm64", "win", "win32", "win64", "windows", "bit", "full", "offline",
        "web", "latest", "release", "stable", "user", "system", "the", "for", "and", "inc", "corporation", "corp", "ltd", "llc", "gmbh",
        "version", "update", "exe", "msi", "portable", "edition", "x86_64", "online", "client", "app", "desktop", "installation",
    };

    public static string DefaultFolder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");

    [GeneratedRegex(@"(?<=[a-z0-9])(?=[A-Z])|(?<=[A-Z])(?=[A-Z][a-z])")]
    private static partial Regex CamelCase();

    [GeneratedRegex(@"^(?<name>.+?) ?\((?<n>\d{1,3})\)(?<ext>\.[^.]+)?$")]
    private static partial Regex CopySuffix();

    /// <summary>Significant words of a product or file name ("VSCodeUserSetup-x64-1.95" -> vs, code)</summary>
    public static HashSet<string> Words(string text)
    {
        var split = CamelCase().Replace(text, " ");
        return split.Split(new[] { ' ', '-', '_', '.', '(', ')', '[', ']', ',', '+', '/', '\\' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(w => w.ToLowerInvariant())
            .Where(w => w.Length >= 2 && !w.All(char.IsDigit) && !(w[0] == 'v' && w.Skip(1).All(char.IsDigit)) && !Stop.Contains(w))
            .ToHashSet();
    }

    /// <summary>Installed app whose name contains every significant word of the installer, or null</summary>
    public static string? MatchInstalled(IEnumerable<string> productNames, IReadOnlyList<(string Name, HashSet<string> Words)> installed) =>
        AllInstalled(productNames, installed).FirstOrDefault();

    private static IEnumerable<string> AllInstalled(IEnumerable<string> productNames, IReadOnlyList<(string Name, HashSet<string> Words)> installed)
    {
        foreach (var product in productNames)
        {
            var w = Words(product);
            if (w.Count == 0 || w.Sum(x => x.Length) < 4) continue;
            foreach (var app in installed)
                if (w.IsSubsetOf(app.Words)) yield return app.Name;
        }
    }

    [GeneratedRegex(@"(?<![\d.])\d{1,5}(\.\d{1,6}){1,3}(?!\d)")]
    private static partial Regex VersionNumber();

    /// <summary>"python-3.14.0-amd64" -> 3.14.0, null = there is none</summary>
    public static Version? VersionIn(string? text) =>
        text is not null && VersionNumber().Match(text) is { Success: true } m && Version.TryParse(m.Value, out var v) ? v : null;

    /// <summary>The installer has a newer version than every installed one, so it is an update that was not installed yet.
    /// False when a version is not known. Only the numbers both have are compared: "3.14" is not older than "3.14.0"</summary>
    public static bool IsNewer(Version? installer, IEnumerable<Version?> installed)
    {
        var all = installed.ToList();
        return installer is not null && all.Count > 0 && all.All(v => v is not null && Compare(installer, v) > 0);

        static int Compare(Version a, Version b)
        {
            int[] x = [a.Major, a.Minor, a.Build, a.Revision], y = [b.Major, b.Minor, b.Build, b.Revision];
            for (int i = 0; i < 4 && x[i] >= 0 && y[i] >= 0; i++)
                if (x[i] != y[i]) return x[i].CompareTo(y[i]);
            return 0;
        }
    }

    public static List<TidyItem> Find(string folder, IEnumerable<string> installedApps, CancellationToken ct, Action<string>? onFile = null,
        IReadOnlyList<string>? exclusions = null, IEnumerable<(string Name, string Version)>? versions = null)
    {
        var known = (versions ?? []).ToLookup(v => v.Name, v => VersionIn(v.Version) ?? VersionIn(v.Name), StringComparer.OrdinalIgnoreCase);
        var installed = installedApps.Distinct(StringComparer.OrdinalIgnoreCase).Select(n => (n, Words(n))).Where(a => a.Item2.Count > 0).ToList();
        var result = new List<TidyItem>();
        var files = SafeWalker.EnumerateFiles(folder, "*", true, ct, excluded: new PathFilter(exclusions ?? [])).ToList();
        var now = DateTime.UtcNow;
        LiveLog.Section($"Downloads tidy: {folder}");

        foreach (var f in files)
        {
            ct.ThrowIfCancellationRequested();
            onFile?.Invoke(f.Path);
            var ext = Path.GetExtension(f.Name).ToLowerInvariant();

            if (ext is ".crdownload" or ".part" or ".partial" or ".download" or ".opdownload" && now - SafeWalker.Since(File.GetCreationTimeUtc(f.Path), f.LastWriteUtc) > TimeSpan.FromDays(2))
            {
                result.Add(new TidyItem(f.Path, f.Length, f.LastWriteUtc, TidyReason.UnfinishedDownload, "Unfinished download, not touched for days"));
                continue;
            }

            if (ext is ".exe" or ".msi" or ".msix" or ".msixbundle" or ".appx" && now - f.LastWriteUtc > TimeSpan.FromDays(1))
            {
                var names = new List<string>();
                var version = VersionIn(Path.GetFileNameWithoutExtension(f.Name));
                try
                {
                    var vi = FileVersionInfo.GetVersionInfo(f.Path);
                    if (!string.IsNullOrWhiteSpace(vi.ProductName)) names.Add(vi.ProductName);
                    if (!string.IsNullOrWhiteSpace(vi.FileDescription)) names.Add(vi.FileDescription);
                    version ??= VersionIn(vi.ProductVersion) ?? VersionIn(vi.FileVersion);
                }
                catch { /* no version resource */ }
                names.Add(Path.GetFileNameWithoutExtension(f.Name));
                if (ext == ".exe" && !LooksLikeInstaller(names, Path.GetDirectoryName(f.Path)!, folder)) continue;
                var apps = AllInstalled(names, installed).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                if (apps.Count > 0 && !IsNewer(version, apps.SelectMany(a => known[a])))
                {
                    var app = apps[0];
                    result.Add(new TidyItem(f.Path, f.Length, f.LastWriteUtc, TidyReason.InstallerOfInstalledApp, $"Installer of “{app}”, which is already installed"));
                    continue;
                }
            }

            if (ext == ".zip" && ExtractedTo(f.Path) is { } dir)
                result.Add(new TidyItem(f.Path, f.Length, f.LastWriteUtc, TidyReason.AlreadyExtracted, $"Already extracted to “{Path.GetFileName(dir)}”"));
        }

        // "report (1).pdf" identical to "report.pdf" next to it
        var byPath = new Dictionary<string, FsEntry>(StringComparer.OrdinalIgnoreCase);
        foreach (var f in files) byPath.TryAdd(f.Path, f); // a case-sensitive folder (WSL) may hold "a.txt" and "A.txt"
        var listed = result.Select(r => r.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var f in files)
        {
            ct.ThrowIfCancellationRequested();
            var m = CopySuffix().Match(f.Name);
            if (!m.Success) continue;
            var original = Path.Combine(Path.GetDirectoryName(f.Path)!, m.Groups["name"].Value.TrimEnd() + m.Groups["ext"].Value);
            if (!byPath.TryGetValue(original, out var o) || o.Length != f.Length || listed.Contains(f.Path)) continue;
            if (SameContent(o.Path, f.Path))
                result.Add(new TidyItem(f.Path, f.Length, f.LastWriteUtc, TidyReason.DownloadedTwice, $"Same as “{o.Name}”"));
        }

        LiveLog.Done($"Downloads tidy: {result.Count:N0} items, {ByteSize.Format(result.Sum(r => r.Size))}");
        return result;
    }

    /// <summary>An exe inside an unpacked folder is usually the portable program itself, not its installer</summary>
    public static bool LooksLikeInstaller(IReadOnlyList<string> names, string dir, string root)
    {
        if (names.Any(n => (n.Contains("setup", StringComparison.OrdinalIgnoreCase) || n.Contains("install", StringComparison.OrdinalIgnoreCase))
                           && !n.Contains("uninst", StringComparison.OrdinalIgnoreCase))) return true;
        return PathSafety.IsSameOrUnder(root, dir) && !Directory.EnumerateFiles(dir, "*.dll").Any();
    }

    /// <summary>Folder next to the archive that already holds all of its files with the same sizes, or null</summary>
    public static string? ExtractedTo(string zipPath)
    {
        var dir = Path.GetDirectoryName(zipPath)!;
        var baseName = Path.GetFileNameWithoutExtension(zipPath);
        var candidate = Path.Combine(dir, baseName);
        if (!Directory.Exists(candidate)) return null;
        try
        {
            using var zip = ZipFile.OpenRead(zipPath);
            var entries = zip.Entries.Where(e => !string.IsNullOrEmpty(e.Name)).ToList();
            if (entries.Count == 0) return null;
            // archives often hold a single top folder with the same name
            foreach (var root in new[] { candidate, Path.Combine(candidate, "..") })
            {
                bool all = entries.All(e =>
                {
                    var p = Path.Combine(Path.GetFullPath(root), e.FullName.Replace('/', Path.DirectorySeparatorChar));
                    return File.Exists(p) && new FileInfo(p).Length == e.Length;
                });
                if (all && (root == candidate || entries.All(e => e.FullName.StartsWith(baseName + "/", StringComparison.OrdinalIgnoreCase))))
                    return candidate;
            }
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException) { }
        return null;
    }

    private static bool SameContent(string a, string b)
    {
        try
        {
            using var fa = File.OpenRead(a);
            using var fb = File.OpenRead(b);
            return SHA256.HashData(fa).AsSpan().SequenceEqual(SHA256.HashData(fb));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }
}
