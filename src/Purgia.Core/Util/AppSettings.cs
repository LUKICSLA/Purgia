using System.Text.Json;
using System.Text.Json.Nodes;

namespace Purgia.Core.Util;

/// <summary>App settings (edited only in Settings)</summary>
public sealed class AppSettings
{
    /// <summary>Tools delete to the Recycle Bin</summary>
    public bool UseRecycleBinForTools { get; set; } = true;

    /// <summary>Skip temp files younger than this (hours)</summary>
    public int TempMinAgeHours { get; set; } = 24;

    /// <summary>Show a confirmation before cleaning</summary>
    public bool ConfirmBeforeDelete { get; set; } = true;

    /// <summary>Write the list of deleted files to the log</summary>
    public bool WriteLog { get; set; } = true;

    /// <summary>Number of days logs are kept</summary>
    public int KeepLogsDays { get; set; } = 30;

    /// <summary>Analyzer: merge files below this size (KB)</summary>
    public int AnalyzerGroupSmallFilesKb { get; set; } = 1024;

    /// <summary>desktop.ini / Thumbs.db only = empty</summary>
    public bool EmptyFoldersIgnoreJunkFiles { get; set; } = true;

    /// <summary>Traversal threads (1 = safest)</summary>
    public int ScanThreads { get; set; } = 1;

    /// <summary>Read the file table of NTFS drives directly (administrator)</summary>
    public bool FastDriveScan { get; set; } = true;

    /// <summary>Skip virtualized folders</summary>
    public bool SkipVirtualizedFolders { get; set; } = true;

    /// <summary>Show the live log below the page content</summary>
    public bool ShowLiveLog { get; set; } = true;

    /// <summary>Number of live log lines (3 - 15)</summary>
    public int LiveLogLines { get; set; } = 10;

    /// <summary>Auto-clean: Off / Daily / Weekly / Monthly; the rest is explained in <see cref="SystemTools.AutoCleanRules"/></summary>
    public string AutoCleanSchedule { get; set; } = "Off";
    public string AutoCleanTime { get; set; } = "12:00";
    public DayOfWeek AutoCleanDay { get; set; } = DayOfWeek.Sunday;
    public bool AutoCleanOnlyIdle { get; set; }
    public bool AutoCleanOnBattery { get; set; }
    public int AutoCleanBelowFreePercent { get; set; }
    public int AutoCleanUntilFreePercent { get; set; }
    public int AutoCleanMinCategoryMb { get; set; }
    public bool AutoCleanSkipComingBack { get; set; } = true;
    public bool AutoCleanSkipRunning { get; set; }
    /// <summary>Show a notification with the result</summary>
    public bool AutoCleanNotify { get; set; }
    /// <summary>Use <see cref="AutoCleanCategories"/> instead of the selection on the Cleanup page</summary>
    public bool AutoCleanOwnCategories { get; set; }
    public Dictionary<string, bool> AutoCleanCategories { get; set; } = new();

    /// <summary>Context menu item</summary>
    public bool ExplorerContextMenu { get; set; }

    /// <summary>"Uninstall with Purgia" on programs and shortcuts</summary>
    public bool ExplorerUninstallMenu { get; set; }

    /// <summary>"Erase securely with Purgia" on files, folders and drives</summary>
    public bool ExplorerEraseMenu { get; set; }

    /// <summary>Last method chosen on the Secure erase page</summary>
    public string EraseMethod { get; set; } = "nist";

    /// <summary>Overwrite everything Purgia deletes (Recycle Bin skipped)</summary>
    public bool SecureDeleteAll { get; set; }
    public string SecureDeleteWipe { get; set; } = "nist";

    /// <summary>Check for updates at startup</summary>
    public bool CheckForAppUpdates { get; set; } = true;

    /// <summary>Look for recommendations when the window opens</summary>
    public bool AdvisorOnStart { get; set; } = true;

    /// <summary>Remember how fast cleaned categories fill up again</summary>
    public bool AdvisorLearn { get; set; } = true;

    /// <summary>Update channel: "stable" = published releases, "nightly" = automatic nightly builds</summary>
    public string UpdateChannel { get; set; } = "stable";

    /// <summary>Background monitoring</summary>
    public bool MonitorEnabled { get; set; }

    /// <summary>Low-space alert (GB)</summary>
    public int MonitorLowSpaceGb { get; set; } = 10;

    /// <summary>Junk alert (GB)</summary>
    public int MonitorJunkGb { get; set; } = 2;

    /// <summary>Clean browser cache after closing</summary>
    public bool MonitorCleanBrowsersOnClose { get; set; }
    /// <summary>Colour theme: "system", "light" or "dark"</summary>
    public string Theme { get; set; } = "system";
    /// <summary>Clean the auto-clean categories by itself when the system drive runs low</summary>
    public bool MonitorAutoCleanLowSpace { get; set; }
    /// <summary>Folders moved to another drive (a junction stays at the original path)</summary>
    public List<IO.MovedFolder> MovedFolders { get; set; } = new();
    /// <summary>Apps put to sleep by the performance optimizer, with what to restore</summary>
    public List<SystemTools.SleepingApp> SleepingApps { get; set; } = new();
    /// <summary>Put sleeping apps back to sleep when they switch their background items on again</summary>
    public bool MonitorKeepAppsAsleep { get; set; } = true;
    /// <summary>Read the state of the disks once a day and warn when it gets worse</summary>
    public bool MonitorDisks { get; set; } = true;

    /// <summary>Purgi, the guide character (tour, Overview, help for each page)</summary>
    public bool ShowGuide { get; set; } = true;

    /// <summary>Favorite pages in the menu</summary>
    public List<string> MenuFavorites { get; set; } = new();
    /// <summary>Open groups in the menu; null = never changed</summary>
    public List<string>? MenuOpenGroups { get; set; }

    // ---- statistics (not settings, just stored state)
    public long StatsBytesFreed { get; set; }
    public long StatsFilesDeleted { get; set; }
    public int StatsRuns { get; set; }
    public DateTime? StatsLastRunUtc { get; set; }
    public string? LastAutoCleanText { get; set; }
    public string? LastDefragText { get; set; }
    /// <summary>The bar offering the move to Program Files was closed</summary>
    public bool MoveOffered { get; set; }

    public void AddStats(long bytes, long files)
    {
        if (bytes <= 0 && files <= 0) return;
        StatsBytesFreed += Math.Max(0, bytes);
        StatsFilesDeleted += Math.Max(0, files);
        StatsRuns++;
        StatsLastRunUtc = DateTime.UtcNow;
    }

    /// <summary>Never-deleted paths</summary>
    public List<string> Exclusions { get; set; } = new();

    /// <summary>Custom cleanup rules</summary>
    public List<Cleaning.CustomCleanRule> CustomRules { get; set; } = new();
    /// <summary>Daily free space of fixed drives (disk-full forecast)</summary>
    public List<Analysis.FreeSpaceSample> FreeSpaceHistory { get; set; } = new();

    /// <summary>Remembered category selection</summary>
    public Dictionary<string, bool> CategorySelection { get; set; } = new();
}

public static class SettingsStore
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
    private static readonly object Gate = new();

    public static string Folder { get; } = AppFolders.Settings;

    public static string FilePath => Path.Combine(Folder, "settings.json");

    public static AppSettings Load() => Load(FilePath);
    public static bool Save(AppSettings settings) => Save(settings, FilePath);

    /// <summary>Settings hold the exclusions, so a damaged file must not quietly turn into defaults: the previous version is used
    /// and the damaged file is kept next to it</summary>
    public static AppSettings Load(string file)
    {
        lock (Gate)
        {
            for (int attempt = 0; ; attempt++)
            {
                try { return Read(file) ?? new AppSettings(); }
                catch (FileNotFoundException) when (attempt >= 2 || !File.Exists(Backup(file))) { return new AppSettings(); }
                catch (DirectoryNotFoundException) { return new AppSettings(); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && attempt < 5)
                {
                    Thread.Sleep(40); // another Purgia process (monitor, automatic cleanup) is writing it right now
                }
                catch (Exception ex)
                {
                    Log.Write("ERROR settings cannot be read: " + ex.Message);
                    if (ex is JsonException or NotSupportedException)
                        try { File.Copy(file, file + ".damaged", overwrite: true); } catch { }
                    try { return Read(Backup(file)) ?? new AppSettings(); }
                    catch { return new AppSettings(); }
                }
            }
        }
    }

    // ---------------------------------------------------------------- more Purgia processes at once

    public static AppSettings Clone(AppSettings s) => Node(s).Deserialize<AppSettings>(Json)!;

    /// <summary>What is on disk now; null = no file or it cannot be read, then the copy in memory is the better one</summary>
    public static AppSettings? TryLoad(string? file = null)
    {
        file ??= FilePath;
        for (int attempt = 0; ; attempt++)
        {
            try { return Read(file); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && attempt < 5 && File.Exists(file)) { Thread.Sleep(40); }
            catch { return null; }
        }
    }

    /// <summary>Writes only what this process has changed since <paramref name="loaded"/>, so another window or the monitor
    /// does not lose its own changes. Returns the settings as they were written.</summary>
    public static AppSettings SaveChanges(AppSettings loaded, AppSettings mine, string? file = null) => SaveChanges(loaded, mine, out _, file);

    /// <param name="saved">False = the file could not be written, the old settings are still in it</param>
    public static AppSettings SaveChanges(AppSettings loaded, AppSettings mine, out bool saved, string? file = null)
    {
        file ??= FilePath;
        lock (Gate)
        {
            using var one = FileLock.Take(file + ".lock");
            var merged = Merge(loaded, mine, TryLoad(file) ?? loaded);
            saved = Save(merged, file);
            return merged;
        }
    }

    /// <summary>The stored settings with the changes made here (<paramref name="loaded"/> → <paramref name="mine"/>) applied to them.
    /// Lists and selections are merged item by item: two windows can each add an exclusion.</summary>
    public static AppSettings Merge(AppSettings loaded, AppSettings mine, AppSettings stored)
    {
        JsonObject b = Node(loaded), m = Node(mine), s = Node(stored), result = new();
        foreach (var name in m.Select(p => p.Key)) result[name] = MergeValue(name, b[name], m[name], s[name]);
        return result.Deserialize<AppSettings>(Json)!;
    }

    private static JsonObject Node(AppSettings s) => JsonSerializer.SerializeToNode(s, Json)!.AsObject();

    private static JsonNode? MergeValue(string name, JsonNode? loaded, JsonNode? mine, JsonNode? stored)
    {
        if (JsonNode.DeepEquals(mine, loaded)) return stored?.DeepClone();
        if (JsonNode.DeepEquals(stored, loaded)) return mine?.DeepClone();
        // changed by both
        if (name is nameof(AppSettings.StatsBytesFreed) or nameof(AppSettings.StatsFilesDeleted) or nameof(AppSettings.StatsRuns))
            return (long)stored! + (long)mine! - (long)loaded!;
        if (mine is JsonArray && stored is JsonArray)
            return new JsonArray(MergeItems(Items(loaded), Items(mine), Items(stored)).Select(i => i.Value?.DeepClone()).ToArray());
        if (mine is JsonObject && stored is JsonObject)
            return new JsonObject(MergeItems(Items(loaded), Items(mine), Items(stored)).Select(i => KeyValuePair.Create(i.Key, i.Value?.DeepClone())));
        return mine?.DeepClone();
    }

    private static IEnumerable<KeyValuePair<string, JsonNode?>> MergeItems(Dictionary<string, JsonNode?> loaded, Dictionary<string, JsonNode?> mine, Dictionary<string, JsonNode?> stored)
    {
        bool ChangedHere(string key) => mine.TryGetValue(key, out var m) != loaded.TryGetValue(key, out var b) || !JsonNode.DeepEquals(m, b);
        foreach (var i in stored)
            if (!ChangedHere(i.Key)) yield return i;
            else if (mine.TryGetValue(i.Key, out var m)) yield return KeyValuePair.Create(i.Key, m);
        foreach (var i in mine)
            if (!stored.ContainsKey(i.Key) && ChangedHere(i.Key)) yield return i;
    }

    /// <summary>Items of a list or a dictionary by what identifies them</summary>
    private static Dictionary<string, JsonNode?> Items(JsonNode? node)
    {
        var items = new Dictionary<string, JsonNode?>(StringComparer.Ordinal);
        if (node is JsonObject o) foreach (var p in o) items[p.Key] = p.Value;
        if (node is JsonArray a)
            foreach (var v in a)
                items[(v is JsonObject x ? x["Key"] ?? x["Id"] ?? x["Original"] ?? v : v)?.ToJsonString() ?? ""] = v;
        return items;
    }

    private static string Backup(string file) => file + ".bak";

    private static AppSettings? Read(string file) => Repair(JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(file), Json));

    /// <summary>A "null" where the app counts on a value (a file edited by hand) becomes the default, the rest of the file stays valid</summary>
    private static AppSettings? Repair(AppSettings? s)
    {
        if (s is null) return null;
        var defaults = new AppSettings();
        foreach (var p in typeof(AppSettings).GetProperties().Where(p => p.CanRead && p.CanWrite))
        {
            if (p.GetValue(s) is null) p.SetValue(s, p.GetValue(defaults));
            else if (p.GetValue(s) is System.Collections.IList list)
                for (int i = list.Count - 1; i >= 0; i--)
                    if (list[i] is null) list.RemoveAt(i);
        }
        return s;
    }

    public static bool Save(AppSettings settings, string file)
    {
        lock (Gate)
        {
            var tmp = $"{file}.{Environment.ProcessId}.tmp"; // the monitor may be saving at the same time
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
                {
                    JsonSerializer.Serialize(fs, settings, Json);
                    fs.Flush(flushToDisk: true); // without it a power cut can leave a file full of zeros
                }
                // the backup is only ever a version that can be read
                bool keep = false;
                try { keep = File.Exists(file) && Read(file) is not null; } catch { }
                if (keep) File.Replace(tmp, file, Backup(file), ignoreMetadataErrors: true);
                else File.Move(tmp, file, overwrite: true);
                return true;
            }
            catch (Exception ex)
            {
                Log.Write("ERROR settings not saved: " + ex.Message);
                try { File.Delete(tmp); } catch { }
                return false;
            }
        }
    }
}
