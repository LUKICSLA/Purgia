using Purgia.Core.Cleaning;
using Purgia.Core.IO;
using Purgia.Core.SystemTools;
using Purgia.Core.Util;

namespace Purgia.Core.Analysis;

/// <summary>How much thinking a step needs; the plan goes from the first to the last</summary>
public enum PlanRisk
{
    /// <summary>Programs create it again by themselves</summary>
    Safe,
    /// <summary>Most likely not needed any more, but worth a look</summary>
    Review,
    /// <summary>Only the user knows</summary>
    Decide,
}

public enum PlanAction { Clean, EmptyBin, DownloadsTidy, Projects, CloudFiles, Tools, LargeFiles }

/// <summary>One way to free space on the drive</summary>
/// <param name="Bytes">Measured size, never a guess</param>
/// <param name="Target">Folder to open on the page of the step</param>
public sealed record PlanStep(string Id, PlanRisk Risk, PlanAction Action, string Title, string Detail, long Bytes, string? Target = null)
{
    /// <summary>Categories to clean (<see cref="PlanAction.Clean"/>)</summary>
    public IReadOnlyList<CleanCategory> Categories { get; init; } = [];
    /// <summary>Comes back within days - only when nothing better is left</summary>
    public bool ComesBack { get; init; }
    /// <summary>Purgia can do it right from the plan; the rest opens a page where the user picks</summary>
    public bool RunsHere => Action is PlanAction.Clean or PlanAction.EmptyBin;
}

/// <param name="Steps">All steps in the order they should be taken</param>
/// <param name="Needed">Ids of the steps that are enough for the goal</param>
/// <param name="Total">What all steps together free</param>
public sealed record SpacePlanResult(long Goal, IReadOnlyList<PlanStep> Steps, IReadOnlySet<string> Needed, long Total)
{
    public long Missing => Math.Max(0, Goal - Total);
}

/// <summary>"Free up X GB": the least risky steps that together reach the goal</summary>
public static class SpacePlan
{
    private const long MB = 1L << 20, GB = 1L << 30;
    /// <summary>Smaller steps are not worth a line</summary>
    public const long MinStep = 50 * MB;
    private const long LargeFile = 100 * MB;
    private const int LargeFileDays = 180, ProjectDays = 30, CloudDays = 30;

    /// <summary>Kinds of files people keep and forget; parts of games and programs are not among them</summary>
    private static readonly HashSet<string> ForgottenKinds = new(StringComparer.OrdinalIgnoreCase)
    {
        ".iso", ".img", ".zip", ".7z", ".rar", ".tar", ".gz", ".tgz", ".xz", ".exe", ".msi", ".bak", ".old", ".dmg", ".ova",
        ".mp4", ".mkv", ".avi", ".mov", ".wmv", ".m4v", ".mts", ".m2ts", ".ts", ".webm", ".wav",
    };

    /// <summary>Folders of installed games and programs outside Program Files</summary>
    private static readonly HashSet<string> ProgramFolders = new(StringComparer.OrdinalIgnoreCase)
    {
        "steamapps", "Epic Games", "GOG Games", "GOG Galaxy", "XboxGames", "Riot Games", "Battle.net", "Ubisoft Game Launcher", "EA Games",
        "Program Files", "Program Files (x86)", "node_modules", ".git", "AppData",
    };

    /// <summary>Orders the steps and marks the ones that are enough. Never takes a riskier step while a safer one is left</summary>
    public static SpacePlanResult Build(IEnumerable<PlanStep> found, long goal)
    {
        var steps = found.Where(s => s.Bytes > 0).OrderBy(s => s.Risk).ThenBy(s => s.ComesBack).ThenByDescending(s => s.Bytes).ToList();
        var needed = new List<PlanStep>();
        long sum = 0;
        foreach (var s in steps)
        {
            if (sum >= goal) break;
            needed.Add(s);
            sum += s.Bytes;
        }
        // the last step may be big enough to make smaller ones of the same kind unnecessary
        if (needed.Count > 1 && sum > goal)
        {
            var last = needed[^1];
            foreach (var s in needed.Take(needed.Count - 1).Where(s => s.Risk == last.Risk && s.ComesBack == last.ComesBack).OrderBy(s => s.Bytes).ToList())
                if (sum - s.Bytes >= goal) { needed.Remove(s); sum -= s.Bytes; }
        }
        return new SpacePlanResult(goal, steps, needed.Select(s => s.Id).ToHashSet(), steps.Sum(s => s.Bytes));
    }

    /// <summary>A sensible goal for the drive: 15 % free, in steps of 5 GB, 5 to 200 GB</summary>
    public static int SuggestGb(long total, long free) =>
        (int)Math.Clamp(Math.Ceiling((total * 0.15 - free) / GB / 5) * 5, 5, 200);

    /// <summary>What can be freed on one drive. Slow searches run only while the goal is not reached</summary>
    /// <param name="driveRoot">"C:\"</param>
    /// <param name="selection">Ticks of the Cleanup page - what the user turned off stays out</param>
    /// <param name="installedApps">Names of installed programs (installers in Downloads)</param>
    public static List<PlanStep> Find(string driveRoot, long goal, CleanOptions options, IReadOnlyDictionary<string, bool> selection,
        IEnumerable<CleanCategory> categories, AdvisorMemory memory, Func<IEnumerable<string>> installedApps, bool elevated,
        FinderProgress progress, CancellationToken ct)
    {
        LiveLog.Section($"Free up space: {driveRoot}");
        using var _ = MftIndex.Share();
        var steps = new List<PlanStep>();
        var now = DateTime.UtcNow;
        long Found() => steps.Sum(s => s.Bytes);
        bool Here(string? path)
        {
            try { return !string.IsNullOrEmpty(path) && PathSafety.IsSameOrUnder(path, driveRoot); }
            catch (Exception ex) when (SafeWalker.IsIoNoise(ex) || ex is NotSupportedException) { return false; }
        }
        void Add(PlanStep s)
        {
            if (s.Bytes < MinStep) return;
            steps.Add(s);
            LiveLog.Info($"{s.Title}: {ByteSize.Format(s.Bytes)}");
        }
        void Try(string phase, Action work)
        {
            ct.ThrowIfCancellationRequested();
            progress.Phase = phase;
            progress.CurrentPath = "";
            try { work(); }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) { Log.Write($"PLAN {phase}: {ex}"); LiveLog.Warn($"{phase}: {ex.Message}"); } // one failed search must not spoil the plan
        }

        // 1) cache - the same categories automatic cleanup may touch
        Try("Cache and temporary files", () =>
        {
            var measure = new CleanOptions { TempMinAgeHours = options.TempMinAgeHours, Exclusions = options.Exclusions, TotalsOnly = true };
            var lasting = new List<CategoryScanResult>();
            var returning = new List<CategoryScanResult>();
            foreach (var c in categories)
            {
                if (c.Kind != CategoryKind.Files || c.Warning is not null || c.RequiresAdmin && !elevated) continue;
                if (!(selection.TryGetValue(c.Id, out var ticked) ? ticked : c.DefaultEnabled)) continue;
                if (c.Targets.Count == 0 || !c.Targets.All(t => Here(t.Directory))) continue;
                var r = CleanEngine.Scan(c, measure, ct, d => progress.CurrentPath = d);
                if (r.TotalBytes > 0) (memory.CameBackIn(c.Id, now) is null ? lasting : returning).Add(r);
            }
            Add(CacheStep("cache", "Clean cache and temporary files", "Programs create it again when they need it.", lasting, false));
            Add(CacheStep("cache-returning", "Clean caches that fill up quickly", "Helps only for a few days – this came back soon after the last cleanup.", returning, true));
        });

        // 2) Recycle Bin of this drive
        Try("Recycle Bin", () =>
        {
            var (bytes, items) = Deleter.QueryRecycleBin(driveRoot);
            Add(BinStep(bytes, items));
        });

        // 3) downloads that served their purpose
        var counted = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var downloads = DownloadsTidy.DefaultFolder;
        if (Here(downloads) && Directory.Exists(downloads))
            Try("Downloads", () =>
            {
                var tidy = DownloadsTidy.Find(downloads, installedApps(), ct, p => progress.CurrentPath = p, options.Exclusions);
                foreach (var t in tidy) counted.Add(t.Path);
                Add(new PlanStep("downloads", PlanRisk.Review, PlanAction.DownloadsTidy, "Remove finished downloads",
                    $"{tidy.Count:N0} files: installers of programs you already have, extracted archives, files downloaded twice.", tidy.Sum(t => t.Size), downloads));
            });

        // 4) build output of projects nobody worked on lately
        var countedFolders = new List<string>();
        foreach (var root in ProjectArtifactFinder.DefaultRoots().Where(Here))
            Try("Projects", () =>
            {
                FolderReader.Open(driveRoot, s => progress.CurrentPath = s, ct); // shared with the steps below
                var old = ProjectArtifactFinder.Find(root, options.Exclusions, new FinderProgress(), ct).Where(a => a.NewestUtc < now.AddDays(-ProjectDays)).ToList();
                countedFolders.AddRange(old.Select(a => a.Path));
                Add(new PlanStep("projects:" + root, PlanRisk.Review, PlanAction.Projects, "Remove build output of old projects",
                    $"{old.Count:N0} folders such as bin, obj and node_modules in {root}, unchanged for {ProjectDays} days. A build creates them again.", old.Sum(a => a.Bytes), root));
            });

        // 5) cloud files stay in the cloud
        foreach (var root in CloudFiles.Roots().Where(r => Here(r.Path)))
            Try("Cloud files", () =>
            {
                long bytes = CloudFiles.Scan(root, CloudDays, p => progress.CurrentPath = p, ct).Sum(f => f.Size - f.PinnedSize);
                Add(new PlanStep("cloud:" + root.Path, PlanRisk.Review, PlanAction.CloudFiles, $"Keep older {root.Provider} files only in the cloud",
                    $"Not changed for {CloudDays} days. Nothing is deleted, a file downloads again when you open it.", bytes, root.Path));
            });

        // 6) Windows itself
        var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        if (Here(windows))
            Try("Windows", () =>
            {
                var old = Path.Combine(driveRoot, "Windows.old");
                if (Directory.Exists(old))
                    Add(new PlanStep("windowsold", PlanRisk.Decide, PlanAction.Tools, "Remove the previous Windows installation",
                        "Windows.old. Without it you can't go back to the previous version of Windows.", FolderReader.Open(old, s => progress.CurrentPath = s, ct).Measure(old, ct).Bytes));
                Add(new PlanStep("hibernation", PlanRisk.Decide, PlanAction.Tools, "Turn off hibernation",
                    "Removes hiberfil.sys. Hibernation and Fast Startup stop working until you turn them on again.", QuickCheck.HibernationFile(driveRoot).Length));
            });

        // 7) big forgotten files - slow without administrator rights
        if (Found() < goal)
        {
            var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            var root = Here(windows) && Here(profile) ? profile : driveRoot;
            Try("Large files", () =>
            {
                var files = ForgottenFiles(root, now, options.Exclusions.Concat(countedFolders).ToList(), counted, progress, ct);
                Add(new PlanStep("large", PlanRisk.Decide, PlanAction.LargeFiles, "Go through large old files",
                    $"{files.Count:N0} videos, archives, disk images and installers over {ByteSize.Format(LargeFile)}, unchanged for half a year.", files.Sum(f => f.Length), root));
            });
        }

        LiveLog.Done($"Found {ByteSize.Format(Found())} in {steps.Count} steps");
        return steps;
    }

    public static PlanStep BinStep(long bytes, long items) =>
        new("bin", PlanRisk.Review, PlanAction.EmptyBin, "Empty the Recycle Bin", $"{items:N0} items. They can't be restored from it afterwards.", bytes);

    private static PlanStep CacheStep(string id, string title, string detail, List<CategoryScanResult> scans, bool comesBack)
    {
        var top = scans.OrderByDescending(s => s.TotalBytes).Take(3).Select(s => $"{s.Category.Name.Replace(" – cache", "")} {ByteSize.Format(s.TotalBytes)}");
        return new PlanStep(id, PlanRisk.Safe, PlanAction.Clean, title, $"{detail} Largest: {string.Join(", ", top)}.", scans.Sum(s => s.TotalBytes))
        {
            Categories = scans.Select(s => s.Category).ToList(), ComesBack = comesBack,
        };
    }

    /// <summary>Large files of the kinds people forget about, outside the folders of games and programs</summary>
    public static List<FsEntry> ForgottenFiles(string root, DateTime nowUtc, IReadOnlyList<string> exclusions, IReadOnlySet<string> counted,
        FinderProgress progress, CancellationToken ct, long minBytes = LargeFile)
    {
        var excluded = new PathFilter(exclusions);
        var kinds = ForgottenKinds.GetAlternateLookup<ReadOnlySpan<char>>();
        var limit = nowUtc.AddDays(-LargeFileDays);
        bool Enter(string name, string path) => !ProgramFolders.Contains(name) && !PathSafety.IsInSystemArea(path);
        return BigFiles.Find(root, minBytes, excluded, _ => { }, d => { progress.CurrentPath = d; LiveLog.Scan(d); }, ct, Enter)
            .Where(f => kinds.Contains(Path.GetExtension(f.Name.AsSpan())) && f.LastWriteUtc < limit
                        && !counted.Contains(f.Path) && !excluded.Contains(f.Path) && PathSafety.CanUserDelete(f.Path, false, out _))
            .ToList();
    }
}
