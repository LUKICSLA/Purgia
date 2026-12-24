using System.Collections.ObjectModel;
using System.Windows.Input;
using Purgia.Core.SystemTools;
using Purgia.Core.Util;
using Purgia.Wpf.Services;

namespace Purgia.Wpf.ViewModels;

public partial class SettingsViewModel
{
    private static readonly DayOfWeek[] WeekDays =
        { DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday, DayOfWeek.Saturday, DayOfWeek.Sunday };
    private readonly Dictionary<string, bool> _autoCategories;
    private readonly AutoCleanRules _savedAutoClean = new();
    private List<AutoCleanRun> _autoRuns = new();
    private int _autoCleanIndex, _autoCleanDayIndex, _autoRunIndex = -1;
    private string _autoCleanTime = "12:00", _autoCleanTaskProblem = "";
    private bool _autoCleanOnlyIdle;
    private bool _autoCleanOwn;
    private string _autoCleanResult = "", _lastAutoClean = "";

    public int AutoCleanIndex
    {
        get => _autoCleanIndex;
        set
        {
            if (!SetProperty(ref _autoCleanIndex, value)) return;
            OnPropertyChanged(nameof(IsAutoCleanOn));
            OnPropertyChanged(nameof(IsAutoCleanWeekly));
            OnPropertyChanged(nameof(AutoCleanNextText));
        }
    }
    public bool IsAutoCleanOn => AutoCleanIndex > 0;
    public bool IsAutoCleanWeekly => AutoCleanIndex == (int)Purgia.Core.SystemTools.AutoCleanSchedule.Weekly;
    public string AutoCleanTime
    {
        get => _autoCleanTime;
        set { if (value is not null && SetProperty(ref _autoCleanTime, value)) OnPropertyChanged(nameof(AutoCleanNextText)); }
    }
    public string[] AutoCleanTimes { get; } = Enumerable.Range(0, 48).Select(i => $"{i / 2:00}:{i % 2 * 30:00}").ToArray();
    public int AutoCleanDayIndex
    {
        get => _autoCleanDayIndex;
        set { if (SetProperty(ref _autoCleanDayIndex, value)) OnPropertyChanged(nameof(AutoCleanNextText)); }
    }
    public string[] AutoCleanDays { get; } = WeekDays.Select(d => d.ToString()).ToArray();
    public bool AutoCleanOnlyIdle
    {
        get => _autoCleanOnlyIdle;
        set { if (SetProperty(ref _autoCleanOnlyIdle, value)) OnPropertyChanged(nameof(AutoCleanNextText)); }
    }

    /// <summary>"Next run: Sunday 27 Dec 2026 12:00"</summary>
    public string AutoCleanNextText
    {
        get
        {
            var rules = new AutoCleanRules
            {
                Schedule = (AutoCleanSchedule)Math.Max(0, AutoCleanIndex), Time = AutoCleanTime,
                Day = WeekDays[Math.Clamp(AutoCleanDayIndex, 0, 6)], OnlyWhenIdle = AutoCleanOnlyIdle, OnBattery = _savedAutoClean.OnBattery,
            };
            if (AutoClean.NextRun(rules, DateTime.Now) is not { } next) return "";
            return (AutoClean.SameTask(rules, _savedAutoClean) ? "Next run: " : "Next run after you save: ") + $"{next:dddd d MMM yyyy HH:mm}"
                + (AutoCleanOnlyIdle ? ", or later once nobody uses the PC" : "");
        }
    }

    /// <summary>Problem with the saved task in Windows, empty = none</summary>
    public string AutoCleanTaskProblem { get => _autoCleanTaskProblem; private set => SetProperty(ref _autoCleanTaskProblem, value); }
    public ICommand RepairAutoCleanCommand { get; }

    private async Task CheckAutoCleanTaskAsync()
    {
        if (_savedAutoClean.Schedule == Purgia.Core.SystemTools.AutoCleanSchedule.Off) return;
        var exe = Environment.ProcessPath ?? "";
        AutoCleanTaskProblem = await Task.Run(() => AutoClean.TaskState(exe)) switch
        {
            AutoCleanTaskState.Missing => "The scheduled task is missing in Windows, so automatic cleanup does not run.",
            AutoCleanTaskState.Disabled => "The scheduled task is disabled in Windows, so automatic cleanup does not run.",
            AutoCleanTaskState.OtherProgram => "The scheduled task starts a Purgia in another folder, not this one.",
            _ => "",
        };
    }

    /// <summary>Creates the task again as it was saved; changes in the window wait for Save</summary>
    private async Task RepairAutoCleanAsync()
    {
        var exe = Environment.ProcessPath ?? "";
        try { await Task.Run(() => AutoClean.Schedule(_savedAutoClean, exe)); }
        catch (Exception ex) { Dialogs.Error($"Automatic cleanup could not be configured: {ex.Message}"); }
        await CheckAutoCleanTaskAsync();
    }
    public bool AutoCleanOnBattery { get; set; }
    public int AutoCleanBelowFreePercent { get; set; }
    public int AutoCleanUntilFreePercent { get; set; }
    public int AutoCleanMinCategoryMb { get; set; }
    public bool AutoCleanSkipComingBack { get; set; }
    public bool AutoCleanSkipRunning { get; set; }
    public bool AutoCleanNotify { get; set; }
    public bool AutoCleanOwnCategories { get => _autoCleanOwn; set => SetProperty(ref _autoCleanOwn, value); }
    public List<AutoCategoryVm> AutoCategories { get; }
    public ICommand PreviewAutoCleanCommand { get; }
    public ICommand RunAutoCleanCommand { get; }
    public string AutoCleanResult { get => _autoCleanResult; private set => SetProperty(ref _autoCleanResult, value); }
    public ObservableCollection<string> AutoCleanResultLines { get; } = new();
    public ObservableCollection<string> AutoCleanHistoryLines { get; } = new();

    private void LoadAutoCleanHistory()
    {
        AutoCleanHistoryLines.Clear();
        _autoRuns = AutoCleanHistory.Load();
        foreach (var r in _autoRuns) AutoCleanHistoryLines.Add(r.Text);
        AutoRunIndex = _autoRuns.Count > 0 ? 0 : -1;
        LastAutoCleanText = _autoRuns.Count > 0 ? "" : App.LastAutoClean() is { Length: > 0 } last ? last : "has not run yet";
        OnPropertyChanged(nameof(HasAutoRuns));
        OnPropertyChanged(nameof(AutoRunsText));
    }

    public bool HasAutoRuns => _autoRuns.Count > 0;
    /// <summary>"Last 30 days: 4.2 GB in 5 cleanups"</summary>
    public string AutoRunsText
    {
        get
        {
            var recent = _autoRuns.Where(r => r.NotNeeded.Length == 0 && r.Utc > DateTime.UtcNow.AddDays(-30)).ToList();
            return $"Last runs – {ByteSize.Format(recent.Sum(r => r.Freed))} in {recent.Count} {(recent.Count == 1 ? "cleanup" : "cleanups")} in the last 30 days";
        }
    }
    public int AutoRunIndex
    {
        get => _autoRunIndex;
        set
        {
            SetProperty(ref _autoRunIndex, value);
            AutoRunLines.Clear();
            if (value >= 0 && value < _autoRuns.Count)
                foreach (var i in _autoRuns[value].Items) AutoRunLines.Add(i.Text);
        }
    }
    public ObservableCollection<string> AutoRunLines { get; } = new();

    /// <summary>Uses what is set in the window now, also before Save</summary>
    private async Task TryAutoCleanAsync(bool preview)
    {
        if (!preview && !Dialogs.Confirm("Run the automatic cleanup now?\n\nIt permanently deletes cache and temporary files with the rules set here. Preview shows what it would do.", "Automatic cleanup"))
            return;
        var s = SettingsStore.Merge(_opened, ToSettings(), SettingsStore.TryLoad() ?? _opened);
        AutoCleanResultLines.Clear();
        AutoCleanResult = preview ? "Looking…" : "Cleaning…";
        try
        {
            // a preview shows the scheduled run with its limits; when that would do nothing, what the button would do
            var run = await Task.Run(() => AutoClean.RunNow(s, preview ? AutoCleanTrigger.Schedule : AutoCleanTrigger.Manual, CancellationToken.None, preview));
            var now = "";
            if (run.NotNeeded.Length > 0)
            {
                now = $"A scheduled run would do nothing: {run.NotNeeded}. With Run now: ";
                run = await Task.Run(() => AutoClean.RunNow(s, AutoCleanTrigger.Manual, CancellationToken.None, preview: true));
            }
            AutoCleanResult = now + (run.Items.Count == 0 ? "Nothing to clean." : $"Automatic cleanup {run.Summary}:");
            foreach (var i in run.Items) AutoCleanResultLines.Add(i.Text);
            if (preview) return;
            App.AddStats(run.Freed, run.Files);
            LoadAutoCleanHistory();
        }
        catch (Exception ex) { AutoCleanResult = "Error: " + ex.Message; }
    }
    public int ThemeIndex { get; set; }
    public string[] ThemeOptions { get; } = { "Like Windows", "Light", "Dark" };
    public string[] AutoCleanOptions { get; } = { "Off", "Daily", "Weekly", "Monthly (1st day)" };
    public string LastAutoCleanText { get => _lastAutoClean; private set => SetProperty(ref _lastAutoClean, value); }
    public int LiveLogLines { get; set; }
    public bool FastDriveScan { get; set; }
    public bool SkipVirtualizedFolders { get; set; }
    public string VirtualizedFoldersText => string.Join("\n", Purgia.Core.IO.ScanTuning.DefaultVirtualizedDirectories());
    public ObservableCollection<string> Exclusions { get; }
}
