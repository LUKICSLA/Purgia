using Purgia.Core.IO;
using Purgia.Core.Util;

namespace Purgia.Core.Cleaning;

/// <summary>Settings for <see cref="DeepScan"/>; the roots can be replaced in tests</summary>
public sealed class DeepScanOptions
{
    /// <summary>Folders searched for unknown app caches (default: Local, Roaming, LocalLow)</summary>
    public IReadOnlyList<string>? AppDataRoots { get; init; }

    /// <summary>Roots swept for leftover files (default: all fixed, ready drives)</summary>
    public IReadOnlyList<string>? Drives { get; init; }

    /// <summary>How deep app caches are searched under each AppData root</summary>
    public int AppDataMaxDepth { get; init; } = 7;

    /// <summary>Temporary files and incomplete downloads must be at least this old</summary>
    public int StaleDays { get; init; } = 7;

    public IReadOnlyList<string> Exclusions { get; init; } = Array.Empty<string>();

    private PathFilter? _filter;
    internal bool IsExcluded(string path) => (_filter ??= new PathFilter(Exclusions)).Contains(path);
}

/// <summary>
/// Deep scan of the whole PC: finds junk the fixed catalog does not know about
/// </summary>
public static class DeepScan
{
    public const string IdPrefix = "deep.";

    // Chromium disk-cache folders (blockfile or simple cache); recognized by their index files
    private static readonly HashSet<string> DiskCacheNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "Cache", "GPUCache", "DawnCache", "DawnGraphiteCache", "DawnWebGPUCache", "GrShaderCache",
        "GraphiteDawnCache", "ShaderCache", "Media Cache",
    };

    // folders that are never entered during the sweep (by name, anywhere)
    private static readonly HashSet<string> SkipNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ".git", ".svn", ".hg", "node_modules", "Windows.old", "$Recycle.Bin", "System Volume Information",
        "$WinREAgent", "Recovery", "$SysReset", "$Windows.~BT", "$Windows.~WS", "$GetCurrent", "Config.Msi",
    };

    // vendor-like first components: the app name is one level deeper (Local\Microsoft\Teams -> "Microsoft -> Teams")
    private static readonly HashSet<string> VendorFolders = new(StringComparer.OrdinalIgnoreCase)
    {
        "Microsoft", "Google", "Programs", "Packages", "Mozilla", "Apple", "Adobe", "JetBrains", "Temp",
    };

    private static readonly string[] PartialDownloadExt = { ".crdownload", ".opdownload", ".partial", ".part" };
    private static readonly string[] DumpExt = { ".dmp", ".mdmp", ".hdmp" };
    private static readonly HashSet<string> ThumbDbNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "Thumbs.db", "ehthumbs.db", "ehthumbs_vista.db", ".DS_Store",
    };

    private const FileAttributes RecallOnOpen = (FileAttributes)0x40000;
    private const FileAttributes RecallOnDataAccess = (FileAttributes)0x400000;
    private const FileAttributes CloudOnly = FileAttributes.Offline | RecallOnOpen | RecallOnDataAccess;

    private enum Bucket { Temp, Partial, OfficeLock, ThumbDb, Dump, Chkdsk }

    /// <summary>Discovers and measures; returns only non-empty results (largest first)</summary>
    public static List<CategoryScanResult> Run(IReadOnlyList<CleanCategory> known, DeepScanOptions? options = null,
        CancellationToken ct = default, Action<string>? onDirectory = null)
    {
        options ??= new DeepScanOptions();
        var cleanOpt = new CleanOptions { Exclusions = options.Exclusions };

        // folders the catalog already cleans: never counted twice
        var covered = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var c in known)
        foreach (var t in c.Targets)
            TryAdd(covered, t.Directory);

        using var _ = MftIndex.Share(); // AppData and the sweep are on the same drive
        LiveLog.Section("Deep scan: app caches");
        var caches = FindAppCaches(options, covered, ct, onDirectory);
        foreach (var c in caches)
        foreach (var t in c.Targets)
            TryAdd(covered, t.Directory);

        LiveLog.Section("Deep scan: sweeping drives");
        var leftovers = SweepDrives(options, covered, ct, onDirectory);

        var results = new List<CategoryScanResult>();
        foreach (var cat in caches.Concat(leftovers))
        {
            ct.ThrowIfCancellationRequested();
            var r = CleanEngine.Scan(cat, cleanOpt, ct, onDirectory);
            if (r.FileCount > 0) results.Add(r);
        }
        LiveLog.Done($"Deep scan: {results.Count} findings, {ByteSize.Format(results.Sum(r => r.TotalBytes))}");
        return results.OrderByDescending(r => r.TotalBytes).ToList();
    }

    // app cache

    internal static List<CleanCategory> FindAppCaches(DeepScanOptions options, HashSet<string> covered,
        CancellationToken ct, Action<string>? onDirectory)
    {
        var roots = options.AppDataRoots ?? DefaultAppDataRoots();
        // app key -> (display name, root, cache folders)
        var apps = new Dictionary<string, (string Name, string Root, List<string> Dirs)>(StringComparer.OrdinalIgnoreCase);

        foreach (var root in roots)
        {
            if (!Directory.Exists(root) || options.IsExcluded(root)) continue;
            var reader = FolderReader.Open(root, onDirectory, ct, always: true); // the whole drive is swept right after
            var stack = new Stack<(string Dir, int Depth)>();
            stack.Push((root, 0));
            while (stack.Count > 0)
            {
                ct.ThrowIfCancellationRequested();
                var (dir, depth) = stack.Pop();
                onDirectory?.Invoke(dir);

                foreach (var e in reader.Read(dir, Folder))
                {
                    if (IsCovered(covered, e.Path) || ScanTuning.IsSkipped(e.Path) || options.IsExcluded(e.Path)) continue;
                    if (depth == 0 && e.Name.Equals("Temp", StringComparison.OrdinalIgnoreCase)) continue; // %TEMP% has its own category

                    var found = CacheFolders(e);
                    if (found.Count > 0)
                    {
                        var (key, name, appRoot) = AppKey(root, e.Path);
                        if (!apps.TryGetValue(key, out var app))
                            apps[key] = app = (name, appRoot, new List<string>());
                        app.Dirs.AddRange(found.Where(d => !PathSafety.IsProtectedDirectory(d)));
                        continue; // never look inside a cache
                    }
                    if (depth + 1 < options.AppDataMaxDepth && !SkipNames.Contains(e.Name))
                        stack.Push((e.Path, depth + 1));
                }
            }
        }

        var list = new List<CleanCategory>();
        foreach (var (key, app) in apps)
        {
            if (app.Dirs.Count == 0) continue;
            list.Add(new CleanCategory
            {
                Id = IdPrefix + "cache." + Slug(key),
                Group = CleanGroup.Deep,
                Name = $"{app.Name} – cache",
                Description = $"Browser-engine cache (Chromium / Electron / WebView2) found in {app.Root}. Recognized by its own file layout; the app rebuilds it. Settings and sign-ins are kept.",
                Targets = app.Dirs.Distinct(StringComparer.OrdinalIgnoreCase)
                    .Select(d => new CleanTarget { Directory = d, Recursive = true, RemoveEmptyDirs = true }).ToList(),
                DefaultEnabled = true,
            });
        }
        return list;
    }

    /// <summary>Cache folders this directory stands for (empty when it is not a recognized cache)</summary>
    internal static List<string> CacheFolders(FsEntry dir)
    {
        var result = new List<string>();
        if (DiskCacheNames.Contains(dir.Name))
        {
            if (IsDiskCache(dir.Path) || IsDiskCache(Path.Combine(dir.Path, "Cache_Data"))) result.Add(dir.Path);
        }
        else if (dir.Name.Equals("Code Cache", StringComparison.OrdinalIgnoreCase))
        {
            if (IsDiskCache(Path.Combine(dir.Path, "js")) || IsDiskCache(Path.Combine(dir.Path, "wasm"))) result.Add(dir.Path);
        }
        else if (dir.Name.Equals("Crashpad", StringComparison.OrdinalIgnoreCase))
        {
            var reports = Path.Combine(dir.Path, "reports");
            if (Directory.Exists(reports) && File.Exists(Path.Combine(dir.Path, "settings.dat"))) result.Add(reports);
        }
        return result;
    }

    /// <summary>Chromium blockfile cache (index + data_0) or simple cache (index + index-dir)</summary>
    private static bool IsDiskCache(string dir)
    {
        try
        {
            return File.Exists(Path.Combine(dir, "index")) &&
                   (File.Exists(Path.Combine(dir, "data_0")) || Directory.Exists(Path.Combine(dir, "index-dir")));
        }
        catch (Exception ex) when (SafeWalker.IsIoNoise(ex)) { return false; }
    }

    private static (string Key, string Name, string AppRoot) AppKey(string root, string cacheDir)
    {
        var rel = Path.GetRelativePath(root, cacheDir).Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries);
        int take = rel.Length > 2 && VendorFolders.Contains(rel[0]) ? 2 : 1;
        take = Math.Min(take, Math.Max(1, rel.Length - 1));
        var parts = rel.Take(take).ToArray();
        var appRoot = Path.Combine(new[] { root }.Concat(parts).ToArray());
        return (Path.GetFileName(Path.TrimEndingDirectorySeparator(root)) + "\\" + string.Join("\\", parts),
            string.Join(" › ", parts), appRoot);
    }

    // drive sweep
    internal static List<CleanCategory> SweepDrives(DeepScanOptions options, HashSet<string> covered,
        CancellationToken ct, Action<string>? onDirectory)
    {
        var drives = options.Drives ?? DefaultDrives();
        var buckets = Enum.GetValues<Bucket>().ToDictionary(b => b, _ => new List<FsEntry>());
        var gate = new object();
        var now = DateTime.UtcNow;
        var stale = now.AddDays(-options.StaleDays);
        var dayOld = now.AddDays(-1);

        void Consider(FsEntry f, string dir, string driveRoot)
        {
            if ((f.Attributes & CloudOnly) != 0) return;
            if (Classify(f, dir, driveRoot, stale, dayOld) is not { } b) return;
            if (options.IsExcluded(f.Path)) return;
            if (!PathSafety.CanUserDelete(f.Path, false, out _)) return;
            // copied or unpacked here lately: the date of change is the old one
            if (b is Bucket.Temp or Bucket.Partial or Bucket.Dump or Bucket.OfficeLock && File.GetCreationTimeUtc(f.Path) > (b is Bucket.Temp or Bucket.Partial ? stale : dayOld)) return;
            lock (gate) buckets[b].Add(f);
        }

        void Walk(FolderReader reader, string start, string driveRoot)
        {
            var stack = new Stack<string>();
            stack.Push(start);
            while (stack.Count > 0)
            {
                ct.ThrowIfCancellationRequested();
                var dir = stack.Pop();
                onDirectory?.Invoke(dir);
                foreach (var e in reader.Read(dir, FolderOrSuspect))
                {
                    if (e.IsDirectory)
                    {
                        if (CanEnter(e, options, covered)) stack.Push(e.Path);
                    }
                    else Consider(e, dir, driveRoot);
                }
            }
        }

        foreach (var drive in drives)
        {
            ct.ThrowIfCancellationRequested();
            if (!Directory.Exists(drive) || options.IsExcluded(drive)) continue;
            LiveLog.Scan(drive);
            var reader = FolderReader.Open(drive, onDirectory, ct);
            var top = new List<string>();
            foreach (var e in SafeWalker.ReadDirectory(drive))
            {
                if (SafeWalker.IsReparsePoint(e.Attributes)) continue;
                if (!e.IsDirectory) { Consider(e, drive, drive); continue; }
                if (PathSafety.IsInSystemArea(e.Path)) continue; // Windows, Program Files, ProgramData (all top-level)
                if (CanEnter(e, options, covered)) top.Add(e.Path);
            }
            Parallel.ForEach(top, ScanTuning.Parallel(ct), d => Walk(reader, d, drive));
        }

        var cats = new List<CleanCategory>();
        void Add(Bucket b, string id, string name, string description, bool recommended, string? warning = null, int? minAgeHours = null)
        {
            var files = buckets[b];
            if (files.Count == 0) return;
            cats.Add(new CleanCategory
            {
                Id = IdPrefix + id, Group = CleanGroup.Deep, Name = name, Description = description,
                Kind = CategoryKind.Discovered, Discovered = files, Roots = drives.ToList(),
                DefaultEnabled = recommended, Warning = warning, MinAgeHours = minAgeHours,
            });
        }

        int staleHours = options.StaleDays * 24;
        Add(Bucket.Temp, "tmp", "Forgotten temporary files",
            $"*.tmp / *.temp files older than {options.StaleDays} days anywhere outside the system folders – left behind by installers, editors and crashed apps.",
            true, minAgeHours: staleHours);
        Add(Bucket.Partial, "partial", "Unfinished downloads",
            $"*.crdownload, *.opdownload, *.partial and *.part files older than {options.StaleDays} days – downloads that were interrupted and never finished.",
            true, "A download paused in a browser or download manager can no longer be resumed.", staleHours);
        Add(Bucket.OfficeLock, "officelock", "Office lock files (~$…)",
            "Tiny hidden owner files Word, Excel and PowerPoint leave next to documents after a crash.",
            true, minAgeHours: 24);
        Add(Bucket.ThumbDb, "thumbsdb", "Folder thumbnail databases",
            "Thumbs.db, ehthumbs.db and .DS_Store files in folders – Windows no longer needs them (it uses a central cache).",
            true);
        Add(Bucket.Dump, "dumps", "Memory dumps outside Windows",
            "*.dmp / *.mdmp / *.hdmp files left by crashed applications in user folders and on other drives.",
            false, "Keep them if you still want to send a crash report to a developer.", 24);
        Add(Bucket.Chkdsk, "chkdsk", "CHKDSK fragments (FOUND.xxx)",
            "FILE*.CHK pieces of damaged files that CHKDSK saved in FOUND.000… folders at the drive root.",
            false, "Rarely, these pieces still hold something you might want to recover – look at them first.");
        return cats;
    }

    private static bool CanEnter(FsEntry dir, DeepScanOptions options, HashSet<string> covered) =>
        !SkipNames.Contains(dir.Name) && !ScanTuning.IsSkipped(dir.Path) && !IsCovered(covered, dir.Path) && !options.IsExcluded(dir.Path);

    private static bool Folder(ReadOnlySpan<char> name, bool isDirectory, bool isLink) => isDirectory && !isLink;

    /// <summary>Folders and files whose name <see cref="Classify"/> can recognize; must never leave out one it would</summary>
    private static bool FolderOrSuspect(ReadOnlySpan<char> name, bool isDirectory, bool isLink) => !isLink && (isDirectory || LooksLikeLeftover(name));

    internal static bool LooksLikeLeftover(ReadOnlySpan<char> name) =>
        name.StartsWith("~$") || SuspectExt.GetAlternateLookup<ReadOnlySpan<char>>().Contains(Path.GetExtension(name));

    private static readonly HashSet<string> SuspectExt = new(
        PartialDownloadExt.Concat(DumpExt).Concat(ThumbDbNames.Select(n => Path.GetExtension(n))).Concat([".tmp", ".temp", ".chk"]),
        StringComparer.OrdinalIgnoreCase);

    private static Bucket? Classify(FsEntry f, string dir, string driveRoot, DateTime stale, DateTime dayOld)
    {
        var name = f.Name;
        var ext = Path.GetExtension(name);

        if (ThumbDbNames.Contains(name)) return Bucket.ThumbDb;

        if (name.StartsWith("~$", StringComparison.Ordinal) && f.Length is > 0 and <= 1024)
            return f.LastWriteUtc < dayOld ? Bucket.OfficeLock : null;

        if (ext.Equals(".tmp", StringComparison.OrdinalIgnoreCase) || ext.Equals(".temp", StringComparison.OrdinalIgnoreCase))
            return f.LastWriteUtc < stale ? Bucket.Temp : null;

        if (PartialDownloadExt.Any(x => ext.Equals(x, StringComparison.OrdinalIgnoreCase)))
            return f.LastWriteUtc < stale ? Bucket.Partial : null;

        if (DumpExt.Any(x => ext.Equals(x, StringComparison.OrdinalIgnoreCase)))
            return f.LastWriteUtc < dayOld ? Bucket.Dump : null;

        if (ext.Equals(".chk", StringComparison.OrdinalIgnoreCase) && name.StartsWith("FILE", StringComparison.OrdinalIgnoreCase))
        {
            // only directly in X:\FOUND.nnn
            var folder = Path.GetFileName(dir);
            var parent = Path.GetDirectoryName(dir);
            if (folder.StartsWith("FOUND.", StringComparison.OrdinalIgnoreCase) && parent is not null &&
                string.Equals(Path.TrimEndingDirectorySeparator(parent), Path.TrimEndingDirectorySeparator(driveRoot), StringComparison.OrdinalIgnoreCase))
                return Bucket.Chkdsk;
        }
        return null;
    }

    // helpers
    public static List<string> DefaultAppDataRoots()
    {
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return new[] { local, roaming, Path.Combine(profile, "AppData", "LocalLow") }
            .Where(p => !string.IsNullOrWhiteSpace(p) && Directory.Exists(p)).ToList();
    }

    public static List<string> DefaultDrives()
    {
        var list = new List<string>();
        try
        {
            foreach (var d in DriveInfo.GetDrives())
            {
                try { if (d.DriveType == DriveType.Fixed && d.IsReady) list.Add(d.RootDirectory.FullName); }
                catch (Exception ex) when (SafeWalker.IsIoNoise(ex)) { }
            }
        }
        catch (Exception ex) when (SafeWalker.IsIoNoise(ex)) { }
        return list;
    }

    private static void TryAdd(HashSet<string> set, string dir)
    {
        try { set.Add(Path.TrimEndingDirectorySeparator(Path.GetFullPath(dir))); } catch { }
    }

    private static bool IsCovered(HashSet<string> covered, string dir)
    {
        try { return covered.Contains(Path.TrimEndingDirectorySeparator(dir)); }
        catch { return false; }
    }

    private static string Slug(string s)
    {
        var chars = s.ToLowerInvariant().Select(c => char.IsLetterOrDigit(c) ? c : '-').ToArray();
        return string.Join("-", new string(chars).Split('-', StringSplitOptions.RemoveEmptyEntries));
    }
}
