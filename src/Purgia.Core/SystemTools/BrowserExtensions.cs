using System.Diagnostics;
using System.Text.Json;
using Microsoft.Win32;
using Purgia.Core.IO;
using Purgia.Core.Util;

namespace Purgia.Core.SystemTools;

/// <summary>An extension (add-on) installed in a browser profile</summary>
public sealed class BrowserExtension
{
    public required string Browser { get; init; }
    public required string Profile { get; init; }
    public required string Id { get; init; }
    public required string Name { get; init; }
    public string Version { get; init; } = "";
    public string Description { get; init; } = "";
    public bool Enabled { get; init; } = true;
    /// <summary>Can read and change every website</summary>
    public bool AllSites { get; init; }
    /// <summary>Not installed from the browser's own store</summary>
    public bool OutsideStore { get; init; }
    /// <summary>Installed by a policy or another program - only removable there</summary>
    public bool Managed { get; init; }
    public long Size { get; init; }
    public required string Folder { get; init; }
    public bool IsFirefox { get; init; }
    public string BrowserExe { get; init; } = "";
    public string PageUrl { get; init; } = "";
}

/// <summary>Extensions of Chromium browsers (Chrome, Edge, Brave, Vivaldi, Opera) and Firefox</summary>
public static class BrowserExtensions
{
    public sealed record Chromium(string Name, string UserData, string Exe, string Scheme, bool ProfileIsRoot = false);

    public static List<Chromium> ChromiumBrowsers()
    {
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        return new()
        {
            new("Chrome", Path.Combine(local, "Google", "Chrome", "User Data"), AppPath("chrome.exe"), "chrome"),
            new("Edge", Path.Combine(local, "Microsoft", "Edge", "User Data"), AppPath("msedge.exe"), "edge"),
            new("Brave", Path.Combine(local, "BraveSoftware", "Brave-Browser", "User Data"), AppPath("brave.exe"), "brave"),
            new("Vivaldi", Path.Combine(local, "Vivaldi", "User Data"), AppPath("vivaldi.exe"), "vivaldi"),
            new("Opera", Path.Combine(roaming, "Opera Software", "Opera Stable"), AppPath("opera.exe", Path.Combine(local, "Programs", "Opera", "launcher.exe")), "opera", true),
            new("Opera GX", Path.Combine(roaming, "Opera Software", "Opera GX Stable"), Path.Combine(local, "Programs", "Opera GX", "launcher.exe"), "opera", true),
        };
    }

    /// <summary>Exe registered under App Paths (where browsers say they are installed)</summary>
    private static string AppPath(string exe, string fallback = "")
    {
        if (OperatingSystem.IsWindows())
            foreach (var hive in new[] { Registry.CurrentUser, Registry.LocalMachine })
            {
                try
                {
                    using var k = hive.OpenSubKey($@"Software\Microsoft\Windows\CurrentVersion\App Paths\{exe}");
                    if (k?.GetValue("")?.ToString()?.Trim('"') is { Length: > 0 } p && File.Exists(p)) return p;
                }
                catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException) { }
            }
        return fallback;
    }

    public static List<BrowserExtension> List(CancellationToken ct = default)
    {
        var list = new List<BrowserExtension>();
        foreach (var b in ChromiumBrowsers())
        {
            if (!Directory.Exists(b.UserData)) continue;
            var profiles = b.ProfileIsRoot ? new List<string> { b.UserData, Path.Combine(b.UserData, "Default") }.Where(Directory.Exists).ToList()
                : SafeDirs(b.UserData).Where(d => File.Exists(Path.Combine(d, "Preferences"))).ToList();
            foreach (var profile in profiles)
            {
                ct.ThrowIfCancellationRequested();
                list.AddRange(ReadChromiumProfile(b, profile));
            }
        }
        var ff = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Mozilla", "Firefox", "Profiles");
        foreach (var profile in SafeDirs(ff))
        {
            ct.ThrowIfCancellationRequested();
            list.AddRange(ReadFirefoxProfile(profile, AppPath("firefox.exe")));
        }
        return list.OrderBy(e => e.Browser).ThenBy(e => e.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    // ------------------------------------------------------------------ Chromium

    private const int LocationComponent = 5, LocationExternalComponent = 10, LocationPolicy = 9, LocationPolicyDownload = 7,
        LocationUnpacked = 4, LocationCommandLine = 8;

    public static List<BrowserExtension> ReadChromiumProfile(Chromium b, string profile)
    {
        var result = new List<BrowserExtension>();
        var extDir = Path.Combine(profile, "Extensions");
        var settings = ChromiumSettings(profile);
        var profileName = ProfileDisplayName(profile, b.ProfileIsRoot);
        var folders = SafeDirs(extDir).Select(d => (Id: Path.GetFileName(d), Dir: d,
            VersionDir: SafeDirs(d).OrderByDescending(v => v, StringComparer.OrdinalIgnoreCase).FirstOrDefault(v => File.Exists(Path.Combine(v, "manifest.json"))))).ToList();
        // loaded in the developer mode or by a program: they stay in a folder of their own, only the settings know where
        folders.AddRange(settings.Where(s => Location(s.Value) is LocationUnpacked or LocationCommandLine && Path.IsPathFullyQualified(Str(s.Value, "path")))
            .Select(s => (Id: s.Key, Dir: Str(s.Value, "path"), VersionDir: (string?)Str(s.Value, "path"))));
        foreach (var (id, dir, versionDir) in folders)
        {
            if (id.Length != 32 || versionDir is null) continue;
            JsonElement manifest;
            try { manifest = JsonDocument.Parse(File.ReadAllText(Path.Combine(versionDir, "manifest.json"))).RootElement; }
            catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { continue; }

            settings.TryGetValue(id, out var s);
            int location = Location(s);
            if (location is LocationComponent or LocationExternalComponent) continue;
            if (manifest.TryGetProperty("theme", out _)) continue; // themes are not extensions
            bool enabled = true;
            if (s.ValueKind == JsonValueKind.Object)
            {
                if (s.TryGetProperty("state", out var st) && st.TryGetInt32(out var state)) enabled = state == 1;
                if (s.TryGetProperty("disable_reasons", out var dr) && ((dr.ValueKind == JsonValueKind.Number && dr.GetInt32() != 0) || (dr.ValueKind == JsonValueKind.Array && dr.GetArrayLength() > 0))) enabled = false;
            }
            var update = Str(manifest, "update_url");
            bool fromStore = update.Contains("google.com", StringComparison.OrdinalIgnoreCase) || update.Contains("microsoft.com", StringComparison.OrdinalIgnoreCase)
                || update.Contains("opera.com", StringComparison.OrdinalIgnoreCase)
                || (s.ValueKind == JsonValueKind.Object && s.TryGetProperty("from_webstore", out var fw) && fw.ValueKind == JsonValueKind.True);
            result.Add(new BrowserExtension
            {
                Browser = b.Name, Profile = profileName, Id = id,
                Name = Localize(Str(manifest, "name"), manifest, versionDir) is { Length: > 0 } n ? n : id,
                Description = Localize(Str(manifest, "description"), manifest, versionDir),
                Version = Str(manifest, "version"), Enabled = enabled,
                AllSites = HasAllSites(manifest), OutsideStore = !fromStore || location is LocationUnpacked or LocationCommandLine, Managed = location is LocationPolicy or LocationPolicyDownload,
                Size = SafeWalker.MeasureTree(dir).Bytes, Folder = dir, BrowserExe = b.Exe,
                PageUrl = $"{b.Scheme}://extensions/?id={id}",
            });
        }
        return result;
    }

    /// <summary>How the extension got into the browser (ManifestLocation of Chromium)</summary>
    private static int Location(JsonElement settings) =>
        settings.ValueKind == JsonValueKind.Object && settings.TryGetProperty("location", out var v) && v.TryGetInt32(out var l) ? l : 1;

    /// <summary>extensions.settings from Preferences and Secure Preferences</summary>
    private static Dictionary<string, JsonElement> ChromiumSettings(string profile)
    {
        var map = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        foreach (var file in new[] { "Secure Preferences", "Preferences" })
        {
            try
            {
                var path = Path.Combine(profile, file);
                if (!File.Exists(path)) continue;
                var root = JsonDocument.Parse(File.ReadAllText(path)).RootElement;
                if (root.TryGetProperty("extensions", out var ext) && ext.TryGetProperty("settings", out var settings) && settings.ValueKind == JsonValueKind.Object)
                    foreach (var p in settings.EnumerateObject()) map.TryAdd(p.Name, p.Value);
            }
            catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { }
        }
        return map;
    }

    private static string ProfileDisplayName(string profile, bool isRoot)
    {
        if (isRoot) return "";
        try
        {
            var root = JsonDocument.Parse(File.ReadAllText(Path.Combine(profile, "Preferences"))).RootElement;
            if (root.TryGetProperty("profile", out var p) && Str(p, "name") is { Length: > 0 } n) return n;
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { }
        return Path.GetFileName(profile);
    }

    /// <summary>"__MSG_appName__" from _locales (English, the default locale, or any)</summary>
    public static string Localize(string text, JsonElement manifest, string extDir)
    {
        if (!text.StartsWith("__MSG_", StringComparison.Ordinal) || !text.EndsWith("__", StringComparison.Ordinal)) return text;
        var key = text[6..^2];
        var locales = Path.Combine(extDir, "_locales");
        var order = new[] { "en", "en_US", "en_GB", Str(manifest, "default_locale") }.Where(l => l.Length > 0).Distinct()
            .Concat(SafeDirs(locales).Select(Path.GetFileName).OfType<string>());
        foreach (var loc in order)
        {
            try
            {
                var file = Path.Combine(locales, loc, "messages.json");
                if (!File.Exists(file)) continue;
                var root = JsonDocument.Parse(File.ReadAllText(file), new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true }).RootElement;
                foreach (var p in root.EnumerateObject())
                    if (p.Name.Equals(key, StringComparison.OrdinalIgnoreCase) && Str(p.Value, "message") is { Length: > 0 } m) return m;
            }
            catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { }
        }
        return key;
    }

    public static bool HasAllSites(JsonElement manifest)
    {
        foreach (var prop in new[] { "permissions", "host_permissions" })
        {
            if (!manifest.TryGetProperty(prop, out var arr) || arr.ValueKind != JsonValueKind.Array) continue;
            foreach (var p in arr.EnumerateArray())
                if (p.ValueKind == JsonValueKind.String && p.GetString() is "<all_urls>" or "*://*/*" or "http://*/*" or "https://*/*") return true;
        }
        if (manifest.TryGetProperty("content_scripts", out var cs) && cs.ValueKind == JsonValueKind.Array)
            foreach (var c in cs.EnumerateArray())
                if (c.TryGetProperty("matches", out var m) && m.ValueKind == JsonValueKind.Array)
                    foreach (var p in m.EnumerateArray())
                        if (p.GetString() is "<all_urls>" or "*://*/*" or "http://*/*" or "https://*/*") return true;
        return false;
    }

    // ------------------------------------------------------------------ Firefox

    public static List<BrowserExtension> ReadFirefoxProfile(string profile, string exe)
    {
        var result = new List<BrowserExtension>();
        var file = Path.Combine(profile, "extensions.json");
        if (!File.Exists(file)) return result;
        try
        {
            var root = JsonDocument.Parse(File.ReadAllText(file)).RootElement;
            if (!root.TryGetProperty("addons", out var addons) || addons.ValueKind != JsonValueKind.Array) return result;
            foreach (var a in addons.EnumerateArray())
            {
                if (Str(a, "type") != "extension" || Str(a, "location") != "app-profile") continue;
                var name = a.TryGetProperty("defaultLocale", out var dl) ? Str(dl, "name") : "";
                var path = Str(a, "path");
                bool active = a.TryGetProperty("active", out var act) && act.ValueKind == JsonValueKind.True;
                bool allSites = false;
                if (a.TryGetProperty("userPermissions", out var up) && up.ValueKind == JsonValueKind.Object && up.TryGetProperty("origins", out var origins) && origins.ValueKind == JsonValueKind.Array)
                    allSites = origins.EnumerateArray().Any(o => o.GetString() is "<all_urls>" or "*://*/*" or "http://*/*" or "https://*/*");
                long size = File.Exists(path) ? new FileInfo(path).Length : Directory.Exists(path) ? SafeWalker.MeasureTree(path).Bytes : 0;
                bool signed = a.TryGetProperty("signedState", out var ss) && ss.TryGetInt32(out var sv) && sv > 0;
                result.Add(new BrowserExtension
                {
                    Browser = "Firefox", Profile = Path.GetFileName(profile).Split('.').Last(), Id = Str(a, "id"),
                    Name = name.Length > 0 ? name : Str(a, "id"),
                    Description = a.TryGetProperty("defaultLocale", out var d2) ? Str(d2, "description") : "",
                    Version = Str(a, "version"), Enabled = active, AllSites = allSites, OutsideStore = !signed,
                    Size = size, Folder = path, IsFirefox = true, BrowserExe = exe, PageUrl = "about:addons",
                });
            }
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { }
        return result;
    }

    public static bool IsBrowserRunning(BrowserExtension e)
    {
        var name = e.BrowserExe.Length > 0 ? Path.GetFileNameWithoutExtension(e.BrowserExe) : e.IsFirefox ? "firefox" : "";
        if (name.Equals("launcher", StringComparison.OrdinalIgnoreCase)) name = "opera";
        if (name.Length == 0) return false;
        var procs = Process.GetProcessesByName(name);
        foreach (var p in procs) p.Dispose();
        return procs.Length > 0;
    }

    /// <summary>Opens the browser's own page for the extension (Chromium browsers do not allow removing it from outside safely)</summary>
    public static bool OpenInBrowser(BrowserExtension e)
    {
        if (e.BrowserExe.Length == 0 || !File.Exists(e.BrowserExe)) return false;
        Process.Start(new ProcessStartInfo(e.BrowserExe, e.PageUrl) { UseShellExecute = false })?.Dispose();
        return true;
    }

    /// <summary>Firefox: moves the add-on file to the Recycle Bin; Firefox forgets it at the next start (must be closed)</summary>
    public static (bool Ok, string Message) RemoveFirefox(BrowserExtension e)
    {
        if (!e.IsFirefox) return (false, "Only Firefox add-ons can be removed from here.");
        if (IsBrowserRunning(e)) return (false, "Close Firefox first.");
        if (!File.Exists(e.Folder) && !Directory.Exists(e.Folder)) return (false, "The add-on file no longer exists.");
        if (!Deleter.SendToRecycleBin(new[] { e.Folder }, out var error)) return (false, error ?? "The add-on could not be removed.");
        Log.Write($"EXTENSION removed Firefox {e.Name} ({e.Folder})");
        ActivityStore.Count(ActivityCounter.ExtensionsRemoved);
        return (true, $"{e.Name} was removed - Firefox drops it at the next start.");
    }

    private static string Str(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

    private static IEnumerable<string> SafeDirs(string dir)
    {
        try { return Directory.Exists(dir) ? Directory.GetDirectories(dir) : Array.Empty<string>(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return Array.Empty<string>(); }
    }
}
