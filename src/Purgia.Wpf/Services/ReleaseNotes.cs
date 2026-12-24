using System.IO;
using System.IO.Compression;
using System.Xml.Linq;
using Velopack;

namespace Purgia.Wpf.Services;

/// <summary>Release notes to show: <see cref="Version"/> = the version now running, <see cref="PreviousVersion"/> = the one before the last update (null when unknown),
/// <see cref="JustUpdated"/> = shown automatically on the first start after the update (false when opened from the menu)</summary>
internal sealed record WhatsNewInfo(string Version, string? PreviousVersion, string Markdown, bool JustUpdated = true);

/// <summary>
/// "What's new" after an update. The release notes come from the Velopack packages, which the release workflows
/// fill with an automatically generated changelog (vpk pack --releaseNotes).
/// <list type="bullet">
/// <item>Before an update is applied, <see cref="SavePending"/> stores the notes of every release between the installed and the new
/// version (each delta package carries its own notes), so skipped versions are listed too.</item>
/// <item>On start, <see cref="TakeForStartup"/> compares the running version with the one from the last start; when it changed,
/// it returns the stored notes, or the notes of the installed package itself (current\sq.version / packages\*.nupkg).</item>
/// <item><see cref="ForCurrentVersion"/> returns the notes of the running version again (menu "What's new").</item>
/// </list>
/// Every failure is swallowed: no notes simply means no window.
/// </summary>
internal static class ReleaseNotes
{
    private static string Folder => Purgia.Core.Util.SettingsStore.Folder;
    private static string LastVersionPath => Path.Combine(Folder, "last-run-version.txt");
    private static string PendingPath => Path.Combine(Folder, "update-notes.md");
    private static string ShownPath => Path.Combine(Folder, "whats-new.md");
    private const string VersionMarker = "<!-- version: ";
    private const string PreviousMarker = "<!-- previous: ";
    private const string MarkerEnd = "-->";

    private static bool _restartedAfterUpdate;

    /// <summary>Velopack OnRestarted hook: this start follows an applied update (covers the first update, when no last version is stored yet)</summary>
    public static void MarkRestartedAfterUpdate() => _restartedAfterUpdate = true;

    /// <summary>Stores the notes of the downloaded update (newest first) so they can be shown after the restart</summary>
    public static void SavePending(UpdateInfo info)
    {
        try
        {
            var target = info.TargetFullRelease;
            var assets = new List<VelopackAsset>();
            if (!info.IsDowngrade && info.DeltasToTarget is { } deltas) assets.AddRange(deltas);
            assets.Add(target);
            var notes = assets
                .Where(a => !string.IsNullOrWhiteSpace(a.NotesMarkdown))
                .GroupBy(a => Normalize(a.Version.ToString()), StringComparer.OrdinalIgnoreCase)
                .Select(g => g.Last())
                .OrderByDescending(a => a.Version)
                .Select(a => a.NotesMarkdown!.Trim())
                .Distinct()
                .ToList();

            Directory.CreateDirectory(Folder);
            if (notes.Count == 0)
            {
                File.Delete(PendingPath); // the installed package's own notes are used instead
                return;
            }
            File.WriteAllText(PendingPath, Marked(Normalize(target.Version.ToString()), null, string.Join("\n\n", notes)));
        }
        catch
        {
            // best effort - after the update the notes of the installed package are shown
        }
    }

    /// <summary>Another version than at the last start of the main window: after an update or a new installation. Ask before <see cref="TakeForStartup"/></summary>
    public static bool VersionChanged => TryRead(LastVersionPath)?.Trim() is { Length: > 0 } last && !SameVersion(last, App.Version);

    /// <summary>
    /// Call once per start of the main window. Remembers the running version and returns the notes to show when the version
    /// changed since the last start (an update or a channel switch), otherwise null. Null also for copies not installed by Velopack.
    /// </summary>
    public static WhatsNewInfo? TakeForStartup()
    {
        try
        {
            var installed = ReadInstalledPackage();
            if (installed is null) return null; // e.g. a debug build run from bin\
            string current = installed.Value.Version;

            string? last = TryRead(LastVersionPath)?.Trim();
            string? pending = TryRead(PendingPath);
            Directory.CreateDirectory(Folder);
            File.WriteAllText(LastVersionPath, current);
            if (pending is not null) File.Delete(PendingPath);

            // no stored version: fresh install (nothing to show) or the first update to a version with this feature
            bool updated = string.IsNullOrEmpty(last) ? _restartedAfterUpdate : !SameVersion(last, current);
            if (!updated) return null;

            string? notes = null;
            if (pending is not null)
            {
                var (version, _, body) = Unmark(pending);
                if (version is not null && SameVersion(version, current)) notes = body;
            }
            if (string.IsNullOrWhiteSpace(notes)) notes = installed.Value.Notes?.Trim();
            if (string.IsNullOrWhiteSpace(notes)) return null;

            string? previous = string.IsNullOrEmpty(last) ? null : Normalize(last);
            File.WriteAllText(ShownPath, Marked(current, previous, notes)); // for the menu "What's new"
            return new WhatsNewInfo(current, previous, notes);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Notes of the running version for the menu "What's new": the ones shown after the last update (they may cover
    /// several skipped versions), otherwise the installed package's own notes; null when not installed by Velopack or without notes</summary>
    public static WhatsNewInfo? ForCurrentVersion()
    {
        try
        {
            var installed = ReadInstalledPackage();
            if (installed is null) return null;
            string current = installed.Value.Version;

            if (TryRead(ShownPath) is { } shown)
            {
                var (version, previous, body) = Unmark(shown);
                if (version is not null && SameVersion(version, current) && body.Length > 0)
                    return new WhatsNewInfo(current, previous, body, JustUpdated: false);
            }
            var notes = installed.Value.Notes?.Trim();
            return string.IsNullOrEmpty(notes) ? null : new WhatsNewInfo(current, null, notes, JustUpdated: false);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Notes file with the version (and the previous version) in HTML comments at the top</summary>
    private static string Marked(string version, string? previous, string notes) =>
        VersionMarker + version + " " + MarkerEnd + "\n" +
        (previous is null ? "" : PreviousMarker + previous + " " + MarkerEnd + "\n") +
        "\n" + notes.Trim() + "\n";

    private static (string? Version, string? Previous, string Body) Unmark(string text)
    {
        string? version = null, previous = null;
        var lines = text.Replace("\r\n", "\n").Split('\n');
        int i = 0;
        for (; i < lines.Length; i++)
        {
            var line = lines[i].Trim();
            if (line.Length == 0) continue;
            if (!line.EndsWith(MarkerEnd, StringComparison.Ordinal)) break;
            if (line.StartsWith(VersionMarker, StringComparison.Ordinal))
                version = line[VersionMarker.Length..^MarkerEnd.Length].Trim();
            else if (line.StartsWith(PreviousMarker, StringComparison.Ordinal))
                previous = line[PreviousMarker.Length..^MarkerEnd.Length].Trim();
            else break;
        }
        return (version, previous, string.Join("\n", lines.Skip(i)).Trim());
    }

    /// <summary>Version and release notes of the running Velopack package, or null when not installed by Velopack</summary>
    private static (string Version, string? Notes)? ReadInstalledPackage()
    {
        string currentDir = AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        string? root = Path.GetDirectoryName(currentDir);
        if (root is null || !File.Exists(Path.Combine(root, "Update.exe"))) return null;

        string? version = null, notes = null;
        // Velopack keeps the package manifest (nuspec) of the running version next to the program
        var sqVersion = Path.Combine(currentDir, "sq.version");
        if (File.Exists(sqVersion)) (version, notes) = ParseNuspec(File.ReadAllText(sqVersion));

        if (string.IsNullOrWhiteSpace(notes))
        {
            var packages = Path.Combine(root, "packages");
            if (Directory.Exists(packages))
            {
                foreach (var nupkg in Directory.GetFiles(packages, "*.nupkg").OrderByDescending(f => File.GetLastWriteTimeUtc(f)))
                {
                    var (v, n) = ReadNupkg(nupkg);
                    if (v is null || (version is not null && !SameVersion(v, version))) continue;
                    version ??= v;
                    notes = n;
                    break;
                }
            }
        }
        return version is null ? null : (Normalize(version), notes);
    }

    private static (string? Version, string? Notes) ReadNupkg(string path)
    {
        try
        {
            using var zip = ZipFile.OpenRead(path);
            var entry = zip.Entries.FirstOrDefault(e =>
                !e.FullName.Contains('/') && e.FullName.EndsWith(".nuspec", StringComparison.OrdinalIgnoreCase));
            if (entry is null) return (null, null);
            using var reader = new StreamReader(entry.Open());
            return ParseNuspec(reader.ReadToEnd());
        }
        catch
        {
            return (null, null);
        }
    }

    private static (string? Version, string? Notes) ParseNuspec(string xml)
    {
        try
        {
            var doc = XDocument.Parse(xml);
            string? Value(string name) => doc.Descendants().FirstOrDefault(e => e.Name.LocalName == name)?.Value;
            return (Value("version")?.Trim(), Value("releaseNotes"));
        }
        catch
        {
            return (null, null);
        }
    }

    private static string? TryRead(string path)
    {
        try { return File.Exists(path) ? File.ReadAllText(path) : null; }
        catch { return null; }
    }

    /// <summary>"v1.2.3+abc" -> "1.2.3"</summary>
    private static string Normalize(string version)
    {
        var v = version.Trim().TrimStart('v', 'V');
        int plus = v.IndexOf('+');
        return plus >= 0 ? v[..plus] : v;
    }

    private static bool SameVersion(string a, string b) =>
        string.Equals(Normalize(a), Normalize(b), StringComparison.OrdinalIgnoreCase);
}
