using System.Globalization;
using Purgia.Core.Analysis;
using Purgia.Core.Cleaning;
using Purgia.Core.Util;

namespace Purgia.Core.SystemTools;

/// <summary>Automatic cleanup via Task Scheduler (no window, no Recycle Bin, no risky categories)</summary>
public static partial class AutoClean
{
    /// <summary>Every user of the PC has a task of their own</summary>
    public static string TaskName { get; } = SharedTaskName + (UserSid() is { } sid ? $" ({sid})" : "");
    /// <summary>One name for the whole PC up to 1.0.15: a second user could not turn the cleanup on, or took it over</summary>
    private const string SharedTaskName = @"Purgia\Automatic cleanup";
    /// <summary>Task name used by versions up to 1.0.9 (Slovak UI)</summary>
    private const string LegacyTaskName = @"Purgia\Automaticke cistenie";
    /// <summary>Below this share of free space every bit counts - nothing is left for being small or coming back</summary>
    private const double TightShare = 0.10;

    /// <summary>"7:5" -> "07:05", nonsense -> "12:00"</summary>
    public static string NormalizeTime(string? time) =>
        TimeOnly.TryParseExact(time?.Trim(), new[] { "H:m", "H:mm", "HH:mm" }, CultureInfo.InvariantCulture, DateTimeStyles.None, out var t)
            ? t.ToString("HH:mm", CultureInfo.InvariantCulture) : "12:00";

    // ------------------------------------------------------------------ what is cleaned

    /// <summary>Categories automatic cleanup may ever touch: no Recycle Bin, nothing with a warning</summary>
    public static List<CleanCategory> SafeCategories(IEnumerable<CustomCleanRule>? custom = null) =>
        CategoryCatalog.Build(custom).Where(c => c.Kind == CategoryKind.Files && c.Warning is null).ToList();

    /// <summary>Selected safe categories for auto-clean</summary>
    public static List<CleanCategory> SelectCategories(IReadOnlyDictionary<string, bool> selection, IEnumerable<CustomCleanRule>? custom = null) =>
        SafeCategories(custom).Where(c => selection.TryGetValue(c.Id, out var s) ? s : c.DefaultEnabled).ToList();

    /// <summary>Its own selection, or the one of the Cleanup page</summary>
    public static List<CleanCategory> SelectCategories(AppSettings s) =>
        SelectCategories(s.AutoCleanOwnCategories ? s.AutoCleanCategories : s.CategorySelection, s.CustomRules);

    /// <summary>Runs with the user's settings and writes the history (not for a preview)</summary>
    public static AutoCleanRun RunNow(AppSettings s, AutoCleanTrigger trigger, CancellationToken ct, bool preview = false)
    {
        var options = new CleanOptions { TempMinAgeHours = s.TempMinAgeHours, Exclusions = s.Exclusions.ToList() };
        var run = Execute(SelectCategories(s), AutoCleanRules.From(s), options, AdvisorStore.Load(), SystemFreeShare(), trigger, preview, ct,
            SystemDrive()?.TotalSize ?? 0, SystemFreeShare);
        if (!preview) AutoCleanHistory.Add(run);
        return run;
    }

    /// <param name="freeShare">Free share of the system drive (0-1), null = not known</param>
    /// <param name="driveBytes">Size of the system drive, for the goal in a preview</param>
    /// <param name="measure">Free share right now; files may lie on another drive, so the goal is measured, not added up</param>
    /// <param name="preview">Only finds out what would happen</param>
    public static AutoCleanRun Execute(IReadOnlyList<CleanCategory> categories, AutoCleanRules rules, CleanOptions options, AdvisorMemory memory,
        double? freeShare, AutoCleanTrigger trigger, bool preview, CancellationToken ct, long driveBytes = 0, Func<double?>? measure = null)
    {
        var now = DateTime.UtcNow;
        var run = new AutoCleanRun { Utc = now, Trigger = trigger, Preview = preview };
        Log.Write($"=== Automatic cleanup ({trigger}{(preview ? ", preview" : "")})");

        // the limit and the goal belong to the schedule; low space and the button ask for a cleanup right now
        int goal = trigger == AutoCleanTrigger.Schedule && rules.UntilFreePercent > 0 && freeShare is not null ? Math.Max(rules.UntilFreePercent, rules.BelowFreePercent) : 0;
        int enough = rules.BelowFreePercent > 0 ? rules.BelowFreePercent : goal;
        if (trigger == AutoCleanTrigger.Schedule && enough > 0 && freeShare is { } share && share * 100 >= enough)
        {
            run.NotNeeded = $"not needed, {share * 100:0} % of the system drive is free";
            Log.Write("--- Automatic cleanup: " + run.NotNeeded);
            Log.Flush();
            return run;
        }
        bool tight = trigger == AutoCleanTrigger.LowSpace || freeShare < TightShare;

        void Fail(AutoCleanItem item, Exception ex)
        {
            // one broken folder must not stop the others
            item.Action = AutoCleanAction.Failed;
            item.Detail = ex.Message;
            Log.Write($"ERROR automatic cleanup {item.Id}: {ex}");
        }

        var todo = new List<(AutoCleanItem Item, CategoryScanResult Scan, bool Returns)>();
        foreach (var cat in categories)
        {
            ct.ThrowIfCancellationRequested();
            var item = new AutoCleanItem { Id = cat.Id, Name = cat.Name };
            try
            {
                var scan = CleanEngine.Scan(cat, options, ct);
                if (scan.FileCount == 0) continue;
                item.Bytes = scan.TotalBytes;
                var days = rules.SkipComingBack ? memory.CameBackIn(cat.Id, now) : null;
                if (rules.SkipRunning && scan.RunningProcesses.Count > 0)
                {
                    item.Action = AutoCleanAction.SkippedRunning;
                    item.Detail = string.Join(", ", scan.RunningProcesses);
                }
                else if (!tight && scan.TotalBytes < rules.MinCategoryMb * 1024L * 1024) item.Action = AutoCleanAction.SkippedSmall;
                else if (!tight && days is { } d)
                {
                    item.Action = AutoCleanAction.SkippedComesBack;
                    item.Detail = d <= 1 ? "a day" : $"{Math.Ceiling(d):0} days";
                }
                else { todo.Add((item, scan, days is not null)); continue; }
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) { Fail(item, ex); }
            run.Items.Add(item);
        }

        // with a goal: lasting and large first, so that as few caches as possible have to go
        if (goal > 0) todo = todo.OrderBy(t => t.Returns).ThenByDescending(t => t.Item.Bytes).ToList();
        bool Reached() => goal > 0 && run.Freed > 0
            && ((preview ? null : measure?.Invoke()) ?? freeShare + (driveBytes > 0 ? (double)run.Freed / driveBytes : 0)) * 100 >= goal;

        bool reached = false;
        foreach (var (item, scan, _) in todo)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                if (reached = reached || Reached()) item.Action = AutoCleanAction.SkippedEnough;
                else
                {
                    long files = scan.FileCount;
                    if (!preview)
                    {
                        var r = CleanEngine.Clean(scan, options, ct);
                        item.Bytes = r.BytesFreed;
                        files = r.FilesDeleted;
                        if (files == 0) continue; // everything was in use
                    }
                    run.Freed += item.Bytes;
                    run.Files += files;
                }
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) { Fail(item, ex); }
            run.Items.Add(item);
        }
        run.Items = run.Items.OrderBy(i => i.Action).ThenByDescending(i => i.Bytes).ToList();
        Log.Write("--- Automatic cleanup: " + run.Summary);
        Log.Flush();
        return run;
    }

    private static double? SystemFreeShare()
    {
        try { return SystemDrive() is { TotalSize: > 0 } d ? (double)d.AvailableFreeSpace / d.TotalSize : null; }
        catch { return null; }
    }

    private static DriveInfo? SystemDrive()
    {
        try
        {
            var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            return new DriveInfo(Path.GetPathRoot(windows.Length > 0 ? windows : Path.GetTempPath())!);
        }
        catch { return null; }
    }

    internal static (int Code, string Output) Run(string args)
    {
        var r = ProcessRunner.Run("schtasks.exe", args, TimeSpan.FromSeconds(30));
        return (r.Code, r.Text);
    }
}
