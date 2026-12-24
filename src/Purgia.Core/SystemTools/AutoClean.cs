using System.Diagnostics;
using System.Globalization;
using System.Security;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using Purgia.Core.Analysis;
using Purgia.Core.Cleaning;
using Purgia.Core.IO;
using Purgia.Core.Util;

namespace Purgia.Core.SystemTools;

public enum AutoCleanSchedule { Off, Daily, Weekly, Monthly }

public enum AutoCleanTrigger { Schedule, LowSpace, Manual }

public enum AutoCleanAction { Cleaned, SkippedSmall, SkippedComesBack, SkippedRunning, Failed, SkippedEnough }

/// <summary>Is the task in Windows what the settings say?</summary>
public enum AutoCleanTaskState { Ok, Missing, Disabled, OtherProgram, Unknown }

/// <summary>When automatic cleanup runs and what it leaves alone (Settings › Automatic cleanup)</summary>
public sealed record AutoCleanRules
{
    public AutoCleanSchedule Schedule { get; init; }
    /// <summary>"HH:mm"</summary>
    public string Time { get; init; } = "12:00";
    /// <summary>Weekly schedule</summary>
    public DayOfWeek Day { get; init; } = DayOfWeek.Sunday;
    public bool OnlyWhenIdle { get; init; }
    public bool OnBattery { get; init; }
    /// <summary>Clean only when less than this share of the system drive is free; 0 = always</summary>
    public int BelowFreePercent { get; init; }
    /// <summary>Stop once this share of the system drive is free; 0 = clean everything</summary>
    public int UntilFreePercent { get; init; }
    /// <summary>Leave categories smaller than this; 0 = clean all</summary>
    public int MinCategoryMb { get; init; }
    /// <summary>Leave caches that were full again within a week after the last cleanup</summary>
    public bool SkipComingBack { get; init; } = true;
    /// <summary>Leave caches of applications that are running</summary>
    public bool SkipRunning { get; init; }

    public static AutoCleanRules From(AppSettings s) => new()
    {
        Schedule = Enum.TryParse<AutoCleanSchedule>(s.AutoCleanSchedule, out var v) ? v : AutoCleanSchedule.Off,
        Time = AutoClean.NormalizeTime(s.AutoCleanTime),
        Day = Enum.IsDefined(s.AutoCleanDay) ? s.AutoCleanDay : DayOfWeek.Sunday,
        OnlyWhenIdle = s.AutoCleanOnlyIdle,
        OnBattery = s.AutoCleanOnBattery,
        BelowFreePercent = Math.Clamp(s.AutoCleanBelowFreePercent, 0, 90),
        UntilFreePercent = Math.Clamp(s.AutoCleanUntilFreePercent, 0, 90),
        MinCategoryMb = Math.Max(0, s.AutoCleanMinCategoryMb),
        SkipComingBack = s.AutoCleanSkipComingBack && s.AdvisorLearn,
        SkipRunning = s.AutoCleanSkipRunning,
    };
}

/// <summary>What happened to one category</summary>
public sealed class AutoCleanItem
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public AutoCleanAction Action { get; set; }
    /// <summary>Freed; size found for skipped categories and in a preview</summary>
    public long Bytes { get; set; }
    /// <summary>Running application, days, error…</summary>
    public string Detail { get; set; } = "";

    public string Text => $"{Name.Replace(" – cache", "")} · {ByteSize.Format(Bytes)}" + Action switch
    {
        AutoCleanAction.SkippedSmall => " – left, too small",
        AutoCleanAction.SkippedComesBack => $" – left, it came back within {Detail} last time",
        AutoCleanAction.SkippedRunning => $" – left, {Detail} is running",
        AutoCleanAction.SkippedEnough => " – left, enough space is free",
        AutoCleanAction.Failed => $" – failed: {Detail}",
        _ => "",
    };
}

/// <summary>One automatic cleanup</summary>
public sealed class AutoCleanRun
{
    public DateTime Utc { get; set; }
    public AutoCleanTrigger Trigger { get; set; }
    public bool Preview { get; set; }
    public long Freed { get; set; }
    public long Files { get; set; }
    /// <summary>Why nothing was cleaned at all; empty = it was</summary>
    public string NotNeeded { get; set; } = "";
    public List<AutoCleanItem> Items { get; set; } = new();

    public string Summary
    {
        get
        {
            if (NotNeeded.Length > 0) return NotNeeded;
            int cleaned = Items.Count(i => i.Action == AutoCleanAction.Cleaned), failed = Items.Count(i => i.Action == AutoCleanAction.Failed);
            int left = Items.Count - cleaned - failed;
            return (Preview ? "would free " : "freed ") + $"{ByteSize.Format(Freed)} in {cleaned} {(cleaned == 1 ? "category" : "categories")}"
                + (left > 0 ? $", {left} left alone" : "") + (failed > 0 ? $", {failed} failed" : "");
        }
    }

    /// <summary>"23 Dec 2026 12:00 – freed 1.2 GB in 8 categories, low space"</summary>
    public string Text => $"{Utc.ToLocalTime():d MMM yyyy HH:mm} – {Summary}" + (Trigger == AutoCleanTrigger.LowSpace ? " (low disk space)" : "");
}

/// <summary>Last automatic cleanups. A separate file: an open Purgia window rewrites settings.json as a whole and would lose a run done meanwhile.</summary>
public static class AutoCleanHistory
{
    public const int Keep = 30;
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
    private static readonly object Gate = new();

    public static string FilePath { get; set; } = Path.Combine(AppFolders.Settings, "auto-clean.json");

    /// <summary>Newest first</summary>
    public static List<AutoCleanRun> Load()
    {
        try
        {
            if (File.Exists(FilePath)) return JsonSerializer.Deserialize<List<AutoCleanRun>>(File.ReadAllText(FilePath), Json) ?? new();
        }
        catch { /* corrupted file - start again */ }
        return new();
    }

    public static void Add(AutoCleanRun run)
    {
        lock (Gate)
        {
            try
            {
                var all = Load();
                // a daily "not needed" must not push the real cleanups out
                if (run.NotNeeded.Length > 0 && all.Count > 0 && all[0].NotNeeded.Length > 0) all.RemoveAt(0);
                all.Insert(0, run);
                if (all.Count > Keep) all.RemoveRange(Keep, all.Count - Keep);
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
                var tmp = FilePath + ".tmp";
                File.WriteAllText(tmp, JsonSerializer.Serialize(all, Json));
                File.Move(tmp, FilePath, overwrite: true);
            }
            catch (Exception ex) { Log.Write("AUTOCLEAN history: " + ex.Message); }
        }
    }
}

/// <summary>Automatic cleanup via Task Scheduler (no window, no Recycle Bin, no risky categories)</summary>
public static class AutoClean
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

    // ------------------------------------------------------------------ scheduled task

    /// <summary>Renames a legacy task; true if one existed</summary>
    public static bool MigrateLegacy(AutoCleanRules rules, string exePath)
    {
        if (!OperatingSystem.IsWindows()) return false;
        var old = new[] { LegacyTaskName, SharedTaskName }.Where(IsMine).ToList();
        if (old.Count == 0) return false;
        // somebody turned it off in Windows on purpose
        bool disabled = old.All(name => ReadTask(Run($"/Query /TN \"{name}\" /XML").Output, exePath) == AutoCleanTaskState.Disabled);
        foreach (var name in old) Run($"/Delete /F /TN \"{name}\"");
        Log.Write("AUTOCLEAN legacy task removed");
        if (rules.Schedule != AutoCleanSchedule.Off && !disabled)
        {
            try { Schedule(rules, exePath); } catch (Exception ex) { Log.Write("AUTOCLEAN migration failed: " + ex.Message); }
        }
        return true;
    }

    /// <summary>Creates the task again when a reinstall removed it; one that somebody disabled in Windows stays as it is</summary>
    public static void RestoreMissing(AutoCleanRules rules, string exePath)
    {
        if (rules.Schedule == AutoCleanSchedule.Off || TaskState(exePath) != AutoCleanTaskState.Missing) return;
        Schedule(rules, exePath);
        Log.Write("AUTOCLEAN the task was missing after a new installation, created again");
    }

    private static string? UserSid()
    {
        if (!OperatingSystem.IsWindows()) return null;
        using var id = WindowsIdentity.GetCurrent();
        return id.User?.Value;
    }

    /// <summary>A task under a shared name that runs as this user</summary>
    private static bool IsMine(string task)
    {
        if (!OperatingSystem.IsWindows()) return false;
        var (code, xml) = Run($"/Query /TN \"{task}\" /XML");
        if (code != 0) return false;
        using var id = WindowsIdentity.GetCurrent();
        return RunsAs(xml, id.User?.Value ?? "", id.Name);
    }

    /// <summary>Windows writes the SID of the user into the task, older versions the name</summary>
    internal static bool RunsAs(string xml, string sid, string name)
    {
        try
        {
            var root = System.Xml.Linq.XDocument.Parse(xml[xml.IndexOf("<Task", StringComparison.Ordinal)..(xml.LastIndexOf('>') + 1)]).Root!;
            var user = root.Descendants(root.Name.Namespace + "UserId").FirstOrDefault()?.Value.Trim() ?? "";
            return user.Length > 0 && (user.Equals(sid, StringComparison.OrdinalIgnoreCase) || user.Equals(name, StringComparison.OrdinalIgnoreCase));
        }
        catch (Exception ex) when (ex is System.Xml.XmlException or ArgumentOutOfRangeException) { return false; }
    }

    /// <summary>Do these rules need another task than the old ones?</summary>
    public static bool SameTask(AutoCleanRules a, AutoCleanRules b) =>
        a.Schedule == b.Schedule && (a.Schedule == AutoCleanSchedule.Off ||
            a.Time == b.Time && (a.Day == b.Day || a.Schedule != AutoCleanSchedule.Weekly) && a.OnlyWhenIdle == b.OnlyWhenIdle && a.OnBattery == b.OnBattery);

    public static void Schedule(AutoCleanRules rules, string exePath)
    {
        if (!OperatingSystem.IsWindows()) return;
        if (rules.Schedule == AutoCleanSchedule.Off) { Remove(); return; }

        string user;
        using (var id = WindowsIdentity.GetCurrent()) user = id.Name;
        CreateTask(TaskName, TaskXml(rules, user, exePath));
        Log.Write($"AUTOCLEAN scheduled: {rules.Schedule} {rules.Time}");
    }

    /// <summary>Creates a task or replaces it. Nobody can exchange the definition between writing it and Windows reading it:
    /// an administrator writes it where other programs cannot change it, and the file stays open for reading only</summary>
    internal static void CreateTask(string name, string xml)
    {
        var folder = Admin.IsElevated ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Temp") : Path.GetTempPath();
        var file = Path.Combine(folder, $"purgia_task_{Guid.NewGuid():N}.xml");
        try
        {
            using (var fs = new FileStream(file, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            using (var w = new StreamWriter(fs, Encoding.Unicode)) w.Write(xml);
            using var hold = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read);
            using (var r = new StreamReader(hold, Encoding.Unicode, true, -1, leaveOpen: true))
                if (r.ReadToEnd() != xml) throw new InvalidOperationException("The task definition was changed by another program.");
            var (code, output) = Run($"/Create /F /TN \"{name}\" /XML \"{file}\"");
            if (code != 0) throw new InvalidOperationException($"Task Scheduler returned an error: {output}");
        }
        finally
        {
            try { File.Delete(file); } catch { }
        }
    }

    public static string TaskXml(AutoCleanRules rules, string user, string exePath)
    {
        static string Bool(bool b) => b ? "true" : "false";
        var trigger = rules.Schedule switch
        {
            AutoCleanSchedule.Weekly => $"<ScheduleByWeek><WeeksInterval>1</WeeksInterval><DaysOfWeek><{rules.Day} /></DaysOfWeek></ScheduleByWeek>",
            AutoCleanSchedule.Monthly => "<ScheduleByMonth><DaysOfMonth><Day>1</Day></DaysOfMonth><Months>"
                + string.Concat(Enumerable.Range(1, 12).Select(m => $"<{CultureInfo.InvariantCulture.DateTimeFormat.GetMonthName(m)} />")) + "</Months></ScheduleByMonth>",
            _ => "<ScheduleByDay><DaysInterval>1</DaysInterval></ScheduleByDay>",
        };
        // once the PC is idle for 10 minutes; a cleanup that started is finished even when the user comes back
        var idle = !rules.OnlyWhenIdle ? "" : """
            <RunOnlyIfIdle>true</RunOnlyIfIdle>
                <IdleSettings>
                  <Duration>PT10M</Duration>
                  <WaitTimeout>PT12H</WaitTimeout>
                  <StopOnIdleEnd>false</StopOnIdleEnd>
                  <RestartOnIdle>false</RestartOnIdle>
                </IdleSettings>
            """;
        return $"""
            <?xml version="1.0" encoding="UTF-16"?>
            <Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
              <RegistrationInfo>
                <Author>Purgia</Author>
                <Description>Purgia – automatic cleanup of cache and temporary files</Description>
              </RegistrationInfo>
              <Triggers>
                <CalendarTrigger>
                  <StartBoundary>2026-01-01T{NormalizeTime(rules.Time)}:00</StartBoundary>
                  <Enabled>true</Enabled>
                  {trigger}
                </CalendarTrigger>
              </Triggers>
              <Principals>
                <Principal id="Author">
                  <UserId>{SecurityElement.Escape(user)}</UserId>
                  <LogonType>InteractiveToken</LogonType>
                  <RunLevel>LeastPrivilege</RunLevel>
                </Principal>
              </Principals>
              <Settings>
                <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>
                <DisallowStartIfOnBatteries>{Bool(!rules.OnBattery)}</DisallowStartIfOnBatteries>
                <StopIfGoingOnBatteries>{Bool(!rules.OnBattery)}</StopIfGoingOnBatteries>
                <StartWhenAvailable>true</StartWhenAvailable>
                {idle}
                <ExecutionTimeLimit>PT1H</ExecutionTimeLimit>
                <Priority>7</Priority>
                <Enabled>true</Enabled>
              </Settings>
              <Actions Context="Author">
                <Exec>
                  <Command>{SecurityElement.Escape(exePath)}</Command>
                  <Arguments>--auto-clean</Arguments>
                </Exec>
              </Actions>
            </Task>
            """;
    }

    public static void Remove()
    {
        if (!OperatingSystem.IsWindows()) return;
        Run($"/Delete /F /TN \"{TaskName}\"");
        foreach (var name in new[] { LegacyTaskName, SharedTaskName }.Where(IsMine)) Run($"/Delete /F /TN \"{name}\"");
        Log.Write("AUTOCLEAN removed");
    }

    public static bool Exists()
    {
        if (!OperatingSystem.IsWindows()) return false;
        return Run($"/Query /TN \"{TaskName}\"").Code == 0;
    }

    /// <summary>Somebody may delete or disable the task in Windows, or move a portable Purgia</summary>
    public static AutoCleanTaskState TaskState(string exePath)
    {
        if (!OperatingSystem.IsWindows()) return AutoCleanTaskState.Unknown;
        var (code, output) = Run($"/Query /TN \"{TaskName}\" /XML");
        return code < 0 ? AutoCleanTaskState.Unknown : code > 0 ? AutoCleanTaskState.Missing : ReadTask(output, exePath);
    }

    public static AutoCleanTaskState ReadTask(string xml, string exePath)
    {
        try
        {
            // the encoding in the header is not the one schtasks writes with
            var root = System.Xml.Linq.XDocument.Parse(xml[xml.IndexOf("<Task", StringComparison.Ordinal)..(xml.LastIndexOf('>') + 1)]).Root!;
            var ns = root.Name.Namespace;
            if (root.Element(ns + "Settings")?.Element(ns + "Enabled")?.Value.Trim() == "false") return AutoCleanTaskState.Disabled;
            var command = root.Descendants(ns + "Command").FirstOrDefault()?.Value.Trim().Trim('"') ?? "";
            // schtasks garbles accented letters, such paths cannot be compared
            bool comparable = command.All(char.IsAscii) && exePath.All(char.IsAscii);
            return comparable && !command.Equals(exePath, StringComparison.OrdinalIgnoreCase) ? AutoCleanTaskState.OtherProgram : AutoCleanTaskState.Ok;
        }
        catch { return AutoCleanTaskState.Unknown; }
    }

    /// <summary>Next scheduled start (local time), null = off</summary>
    public static DateTime? NextRun(AutoCleanRules rules, DateTime now)
    {
        var at = now.Date + TimeOnly.ParseExact(NormalizeTime(rules.Time), "HH:mm", CultureInfo.InvariantCulture).ToTimeSpan();
        switch (rules.Schedule)
        {
            case AutoCleanSchedule.Daily:
                return at > now ? at : at.AddDays(1);
            case AutoCleanSchedule.Weekly:
                at = at.AddDays(((int)rules.Day - (int)now.DayOfWeek + 7) % 7);
                return at > now ? at : at.AddDays(7);
            case AutoCleanSchedule.Monthly:
                at = at.AddDays(1 - now.Day);
                return at > now ? at : at.AddMonths(1);
            default:
                return null;
        }
    }

    /// <summary>When it last cleaned by itself and when it runs next, in two lines (Overview)</summary>
    /// <param name="history">Newest first</param>
    public static string StatusText(AutoCleanRules rules, IEnumerable<AutoCleanRun> history, DateTime now)
    {
        var last = history.FirstOrDefault(r => r.Trigger != AutoCleanTrigger.Manual && r.NotNeeded.Length == 0);
        return "Last automatic cleanup: " + (last is null ? "none yet" : $"{last.Utc.ToLocalTime():dddd d MMM yyyy HH:mm}")
            + "\nNext automatic cleanup: " + (NextRun(rules, now) is { } next
                ? $"{next:dddd d MMM yyyy HH:mm}" + (rules.OnlyWhenIdle ? ", or later once nobody uses the PC" : "")
                : "not scheduled – turn it on in Settings");
    }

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
        try
        {
            var psi = new ProcessStartInfo(SystemExe.Find("schtasks.exe"), args)
            {
                UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardOutput = true, RedirectStandardError = true,
            };
            using var p = Process.Start(psi)!;
            var o = p.StandardOutput.ReadToEndAsync();
            var e = p.StandardError.ReadToEndAsync();
            p.WaitForExit(30_000);
            return (p.ExitCode, (o.Result + " " + e.Result).Trim());
        }
        catch (Exception ex) { return (-1, ex.Message); }
    }
}
