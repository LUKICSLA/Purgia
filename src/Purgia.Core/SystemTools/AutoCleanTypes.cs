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
