using System.Collections.ObjectModel;
using System.Windows.Input;
using Purgia.Core.Analysis;
using Purgia.Core.Cleaning;
using Purgia.Core.SystemTools;
using Purgia.Core.Util;
using Purgia.Wpf.Mvvm;
using Purgia.Wpf.Services;

namespace Purgia.Wpf.ViewModels;

public sealed class DriveVm
{
    public required string Name { get; init; }
    public required string Label { get; init; }
    public required string Format { get; init; }
    public required string TypeText { get; init; }
    public long Total { get; init; }
    public long Free { get; init; }
    public long Used => Total - Free;
    public double UsedShare => Total > 0 ? (double)Used / Total : 0;
    public bool IsLow => Total > 0 && (double)Free / Total < 0.10;
    public string Title => string.IsNullOrWhiteSpace(Label) ? Name : $"{Label} ({Name.TrimEnd('\\')})";
    public string UsageText => $"Free {ByteSize.Format(Free)} of {ByteSize.Format(Total)}";
    public string PercentText => $"{UsedShare:P0} used";
    /// <summary>"Full in about 40 days at the current pace", empty when stable or unknown</summary>
    public string ForecastText { get; init; } = "";
    public bool HasForecast => ForecastText.Length > 0;
}

public sealed class QuickFindingVm
{
    public required QuickFinding Finding { get; init; }
    public required ICommand ActionCommand { get; init; }
    public string Title => Finding.Title;
    public string Detail => Finding.Detail;
    public bool IsWarning => Finding.IsWarning;
    public string SizeText => Finding.Bytes > 0 ? ByteSize.Format(Finding.Bytes) : "";
    public string ActionText => Finding.ActionText;
    public bool HasAction => Finding.Action != QuickAction.None;
}

public sealed class HealthItemVm
{
    public required HealthItem Item { get; init; }
    public required ICommand ActionCommand { get; init; }
    public string Title => Item.Title;
    public string Detail => Item.Detail;
    public string LevelKey => Item.Level switch { HealthLevel.Good => "ok", HealthLevel.Warning => "warn", HealthLevel.Bad => "bad", _ => "unknown" };
    public string ActionText => Item.ActionText;
    public bool HasAction => Item.Action != HealthAction.None && Item.Level != HealthLevel.Good;
    public string PenaltyText => Item.Penalty > 0 ? $"−{Item.Penalty}" : "";
}

public sealed class AdviceVm
{
    public required Advice Advice { get; init; }
    public required ICommand ActionCommand { get; init; }
    public required ICommand DismissCommand { get; init; }
    public string Title => Advice.Title;
    public string Reason => Advice.Reason;
    public string ActionText => Advice.ActionText;
    public bool CanDismiss => Advice.CanDismiss;
    public string LevelKey => Advice.Severity switch { AdviceSeverity.Critical => "bad", AdviceSeverity.Warning => "warn", _ => "info" };
}

public sealed class DashboardViewModel : PageViewModel
{
    private readonly MainViewModel _main;
    private string _summary = "";

    public DashboardViewModel(MainViewModel main)
    {
        _main = main;
        RefreshCommand = new RelayCommand(() => _ = RefreshAsync(fresh: true));
        FreeUpCommand = new RelayCommand(p => _main.OpenFreeSpace((p as DriveVm)?.Name));
        GoAnalyzerCommand = new RelayCommand(p =>
        {
            if (p is DriveVm d) _main.Analyzer.RootPath = d.Name;
            _main.Navigate(_main.Analyzer);
        });
        GoLargeFilesCommand = new RelayCommand(() => _main.Navigate(_main.LargeFiles));
        GoProjectsCommand = new RelayCommand(() => _main.Navigate(_main.Projects));
        GoDuplicatesCommand = new RelayCommand(() => _main.Navigate(_main.Duplicates));
        GoToolsCommand = new RelayCommand(() => _main.Navigate(_main.Tools));
        CheckCommand = new AsyncCommand(CheckAsync, () => IsIdle && !IsAdvising);
        ToggleResultsCommand = new RelayCommand(() => ShowResults = !ShowResults);
        ShowHiddenAdviceCommand = new RelayCommand(() => ShowAdvice(AdvisorStore.Update(m => m.ShowHidden())));
        PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(IsBusy) or nameof(IsAdvising) or nameof(HealthScoreValue)) OnPropertyChanged(nameof(Mood));
        };
        _ = RefreshAsync(fresh: false);
    }

    public bool ShowGuide => App.Settings.ShowGuide;
    /// <summary>Purgi looks the way the PC feels</summary>
    public Controls.GuideMood Mood => IsBusy || IsAdvising ? Controls.GuideMood.Think : HealthLevelKey switch
    {
        "ok" => Controls.GuideMood.Happy,
        "warn" => Controls.GuideMood.Idle,
        "bad" => Controls.GuideMood.Worry,
        _ => Controls.GuideMood.Hello,
    };
    public void GuideChanged() => OnPropertyChanged(nameof(ShowGuide));

    public override string Title => "Overview";
    public override string Glyph => "";

    public ObservableCollection<DriveVm> Drives { get; } = new();
    public ObservableCollection<QuickFindingVm> Findings { get; } = new();

    private string _statsText = "";
    public string StatsText { get => _statsText; private set => SetProperty(ref _statsText, value); }

    // ------------------------------------------------------------------ PC check: score, recommended steps, all results
    private AdviceInputs? _adviceInputs;
    private List<QuickFinding> _findings = new();
    private int _adviceStatsRuns;
    private bool _isAdvising;
    private string _adviceSummary = "Purgia looks at the state of this PC and recommends what to do next. Nothing is changed.";
    private string _adviceNote = "";
    private string _hiddenAdviceText = "";
    private readonly FinderProgress _adviceProgress = new();

    /// <summary>The most important steps (at most <see cref="Advisor.MaxShown"/>)</summary>
    public ObservableCollection<AdviceVm> Advices { get; } = new();
    public ObservableCollection<HealthItemVm> HealthItems { get; } = new();
    public ICommand CheckCommand { get; }
    public ICommand ToggleResultsCommand { get; }
    public ICommand ShowHiddenAdviceCommand { get; }
    public string AdviceSummary { get => _adviceSummary; private set => SetProperty(ref _adviceSummary, value); }
    public string AdviceNote { get => _adviceNote; private set => SetProperty(ref _adviceNote, value); }
    public string HiddenAdviceText { get => _hiddenAdviceText; private set => SetProperty(ref _hiddenAdviceText, value); }

    private int? _healthScore;
    private string _healthGrade = "";
    private string _scoreNote = "";
    public int? HealthScoreValue
    {
        get => _healthScore;
        private set
        {
            if (!SetProperty(ref _healthScore, value)) return;
            OnPropertyChanged(nameof(HealthScoreText));
            OnPropertyChanged(nameof(HealthLevelKey));
            OnPropertyChanged(nameof(HasResults));
            OnPropertyChanged(nameof(CheckButtonText));
        }
    }
    public string HealthScoreText => HealthScoreValue?.ToString() ?? "–";
    public string HealthLevelKey => HealthScoreValue switch { null => "unknown", >= 75 => "ok", >= 50 => "warn", _ => "bad" };
    public string HealthGrade { get => _healthGrade; private set => SetProperty(ref _healthGrade, value); }
    /// <summary>What the score does not include yet</summary>
    public string ScoreNote { get => _scoreNote; private set => SetProperty(ref _scoreNote, value); }

    public string CheckButtonText => HasResults ? "Check again" : "Check this PC";
    public bool HasResults => HealthScoreValue is not null;
    private bool _showResults;
    public bool ShowResults { get => _showResults; private set { if (SetProperty(ref _showResults, value)) OnPropertyChanged(nameof(ResultsButtonText)); } }
    public string ResultsButtonText => ShowResults ? "Hide all results" : "Show all results";

    /// <summary>The quiet check is running</summary>
    public bool IsAdvising
    {
        get => _isAdvising;
        private set { if (SetProperty(ref _isAdvising, value)) CommandManager.InvalidateRequerySuggested(); }
    }

    /// <summary>Check started by the button: with progress, also asks winget for outdated programs</summary>
    private Task CheckAsync()
    {
        var p = _adviceProgress;
        return RunBusyAsync("Checking this PC…", async ct =>
        {
            await UpdateAdviceAsync(withUpdates: true, ct);
            StatusText = $"PC check finished: {HealthScoreValue}/100 ({HealthGrade}).";
        },
        () => $"{p.Phase} · {p.CurrentPath}",
        () => p.Total > 0 ? (double)p.Processed / p.Total : null);
    }

    /// <summary>When the window opens (Settings > Recommendations)</summary>
    public async Task AdviseOnStartAsync()
    {
        if (!App.Settings.AdvisorOnStart) return;
        await Task.Delay(TimeSpan.FromSeconds(2));
        await AdviseQuietlyAsync();
    }

    /// <summary>In the background, without the network; gives way to any operation the user starts</summary>
    private async Task AdviseQuietlyAsync()
    {
        if (IsAdvising || _main.Pages.Any(p => p.IsBusy)) return;
        IsAdvising = true;
        var before = AdviceSummary;
        AdviceSummary = "Checking the state of this PC…";
        using var cts = new CancellationTokenSource();
        void Stop(string _) => cts.Cancel();
        OperationStarted += Stop;
        try { await UpdateAdviceAsync(withUpdates: false, cts.Token); }
        catch (OperationCanceledException) { AdviceSummary = before; }
        catch (Exception ex)
        {
            Log.Write("ADVISOR " + ex);
            AdviceSummary = "The check did not finish – try it again with the button.";
        }
        finally
        {
            OperationStarted -= Stop;
            IsAdvising = false;
        }
    }

    private async Task UpdateAdviceAsync(bool withUpdates, CancellationToken ct)
    {
        var p = _adviceProgress;
        p.Processed = 0; p.Total = 0; p.Phase = ""; p.CurrentPath = "";
        var settings = App.Settings;
        int statsRuns = settings.StatsRuns;
        var opt = new CleanOptions { TempMinAgeHours = settings.TempMinAgeHours, Exclusions = settings.Exclusions.ToList(), TotalsOnly = true };
        var rules = settings.CustomRules.ToList();
        var selection = new Dictionary<string, bool>(settings.CategorySelection);

        // the same categories the Cleanup page will clean
        var scanTask = Task.Run(() =>
        {
            var ticked = CategoryCatalog.Build(rules).Where(c => selection.TryGetValue(c.Id, out var s) ? s : c.DefaultEnabled).ToList();
            var junk = new List<AdviceJunk>();
            var found = QuickCheck.Run(opt, p, ct, ticked, r => junk.Add(new AdviceJunk(r.Category.Id, r.Category.Name, r.TotalBytes, r.Category.RequiresAdmin)));
            return (Junk: junk, Found: found, BinTicked: ticked.Any(c => c.Kind == CategoryKind.RecycleBin));
        }, ct);
        var startupTask = Task.Run(() =>
        {
            try { return (int?)StartupManager.List().Count(x => x.Enabled); }
            catch (Exception ex) { LiveLog.Warn("Startup programs: " + ex.Message); return null; }
        }, ct);
        var diskProblem = "";
        var diskTask = WithTimeout(async t =>
        {
            var disks = await DiskHealth.QueryAsync(t);
            diskProblem = HealthScore.DiskProblemText(disks);
            var levels = disks.Select(HealthScore.DiskLevel).Where(l => l < 3).ToList();
            return levels.Count == 0 ? null : levels.Max();
        }, TimeSpan.FromSeconds(30), ct);
        var updatesTask = !withUpdates ? Task.FromResult<int?>(null) : WithTimeout(async t =>
        {
            var r = await SoftwareUpdates.CheckAsync(t);
            return r.Error is null ? r.Items.Count : null;
        }, TimeSpan.FromSeconds(30), ct);
        await Task.WhenAll(scanTask, startupTask, diskTask, updatesTask);
        ct.ThrowIfCancellationRequested();

        var (junkSizes, findings, binTicked) = scanTask.Result;
        QuickFinding? Found(QuickKind kind) => findings.FirstOrDefault(f => f.Kind == kind);
        var sys = new DriveInfo(System.IO.Path.GetPathRoot(Environment.GetFolderPath(Environment.SpecialFolder.Windows)) ?? @"C:\");
        var name = sys.Name.TrimEnd('\\');
        var now = DateTime.UtcNow;
        _adviceStatsRuns = statsRuns;
        _adviceInputs = new AdviceInputs
        {
            SystemDrive = name,
            SystemTotalBytes = sys.TotalSize,
            SystemFreeBytes = sys.AvailableFreeSpace,
            DaysUntilFull = DiskForecast.DaysUntilFull(App.Settings.FreeSpaceHistory, name, sys.AvailableFreeSpace, now),
            BytesPerDay = DiskForecast.BytesPerDay(App.Settings.FreeSpaceHistory, name, now),
            Junk = junkSizes,
            RecycleBinBytes = binTicked ? Found(QuickKind.RecycleBin)?.Bytes ?? 0 : 0,
            Elevated = _main.IsAdmin,
            WindowsOldBytes = Found(QuickKind.WindowsOld)?.Bytes ?? 0,
            HibernationBytes = Found(QuickKind.Hibernation)?.Bytes ?? 0,
            DownloadsBytes = Found(QuickKind.Downloads)?.Bytes ?? 0,
            OldDownloadsBytes = Found(QuickKind.Downloads)?.OldBytes ?? 0,
            DownloadsFolder = Found(QuickKind.Downloads)?.Target,
            StartupEnabled = startupTask.Result,
            WorstDiskLevel = diskTask.Result,
            DiskProblem = diskProblem,
            // the quiet check does not ask winget - keep what the last full check found
            OutdatedApps = withUpdates ? updatesTask.Result : _adviceInputs?.OutdatedApps,
            OtherLowDrives = findings.Where(f => f.Kind == QuickKind.LowDrive && f.Target is not null)
                .Select(f => f.Target!.TrimEnd('\\')).Where(d => !d.Equals(name, StringComparison.OrdinalIgnoreCase)).ToList(),
        };
        var sizes = junkSizes.Select(j => (j.Id, j.Bytes)).ToList();
        _findings = findings.Where(f => f.Kind != QuickKind.LowDrive).ToList(); // full drives are among the health items
        ShowAdvice(await Task.Run(() => AdvisorStore.Observe(sizes)));
    }

    private void ShowAdvice(AdvisorMemory memory)
    {
        if (_adviceInputs is not { } inputs) return;
        if (!App.Settings.AdvisorLearn) memory.Categories.Clear();
        var report = Advisor.Evaluate(inputs, memory, DateTime.UtcNow);
        Advices.Clear();
        foreach (var a in report.Items.Take(Advisor.MaxShown))
            Advices.Add(new AdviceVm
            {
                Advice = a,
                ActionCommand = new RelayCommand(() => DoAdvice(a)),
                DismissCommand = new RelayCommand(() => ShowAdvice(AdvisorStore.Update(m => m.Dismiss(a.Id, a.Severity, DateTime.UtcNow)))),
            });
        int more = report.Items.Count - Advices.Count;
        AdviceSummary = report.Items.Count == 0
            ? report.Hidden == 0 ? "Nothing needs to be done – this PC is in good shape." : "Nothing else needs to be done right now."
            : (Advices.Count == 1 ? "One step is worth taking now." : $"{Advices.Count} steps are worth taking now, the most important first.")
              + (more > 0 ? $" {more} less important {(more == 1 ? "one" : "ones")} will follow." : "");
        AdviceNote = report.Note;

        var health = HealthScore.Evaluate(inputs, memory, DateTime.UtcNow);
        HealthItems.Clear();
        foreach (var item in health.Items)
            HealthItems.Add(new HealthItemVm { Item = item, ActionCommand = new RelayCommand(() => DoHealthAction(item.Action)) });
        Findings.Clear();
        foreach (var f in _findings)
            Findings.Add(new QuickFindingVm { Finding = f, ActionCommand = new RelayCommand(() => DoAction(f)) });
        HealthScoreValue = health.Score;
        HealthGrade = health.Grade;
        ScoreNote = inputs.OutdatedApps is null ? "Outdated programs are not included – Check again asks winget for them." : "";
        HiddenAdviceText = report.Hidden == 0 ? "" : $"Show {report.Hidden} put off";
    }

    private void DoAdvice(Advice a)
    {
        AdvisorStore.Update(m => m.Accept(a.Id));
        switch (a.Action)
        {
            case AdviceAction.Cleaner:
                _main.Navigate(_main.Cleaner);
                if (_main.Cleaner.AnalyzeCommand.CanExecute(null)) _main.Cleaner.AnalyzeCommand.Execute(null);
                break;
            case AdviceAction.Analyzer:
                if (a.Target is not null) _main.Analyzer.RootPath = a.Target;
                _main.Navigate(_main.Analyzer);
                break;
            case AdviceAction.DownloadsTidy:
                if (a.Target is not null) _main.DownloadsTidy.RootPath = a.Target;
                _main.Navigate(_main.DownloadsTidy);
                break;
            case AdviceAction.Tools: _main.Navigate(_main.Tools); break;
            case AdviceAction.Startup: _main.Navigate(_main.Startup); break;
            case AdviceAction.DiskHealth: _main.Navigate(_main.Health); break;
            case AdviceAction.Updates: _main.Navigate(_main.Updates); break;
        }
    }

    private static async Task<int?> WithTimeout(Func<CancellationToken, Task<int?>> work, TimeSpan timeout, CancellationToken ct)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeout);
        try { return await work(cts.Token); }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return null; }
        catch (Exception ex) when (ex is not OperationCanceledException) { LiveLog.Warn(ex.Message); return null; }
    }

    private void DoHealthAction(HealthAction action)
    {
        switch (action)
        {
            case HealthAction.Cleaner:
                _main.Navigate(_main.Cleaner);
                if (_main.Cleaner.AnalyzeCommand.CanExecute(null)) _main.Cleaner.AnalyzeCommand.Execute(null);
                break;
            case HealthAction.Startup: _main.Navigate(_main.Startup); break;
            case HealthAction.DiskHealth: _main.Navigate(_main.Health); break;
            case HealthAction.Updates: _main.Navigate(_main.Updates); break;
            case HealthAction.Analyzer: _main.Navigate(_main.Analyzer); break;
        }
    }
    public string Summary { get => _summary; private set => SetProperty(ref _summary, value); }

    public ICommand RefreshCommand { get; }
    public ICommand FreeUpCommand { get; }
    public ICommand GoAnalyzerCommand { get; }
    public ICommand GoLargeFilesCommand { get; }
    public ICommand GoProjectsCommand { get; }
    public ICommand GoDuplicatesCommand { get; }
    public ICommand GoToolsCommand { get; }

    public override void OnActivated()
    {
        _ = RefreshAsync(fresh: true);
        // something was cleaned since the last check - the recommendations are out of date
        if (_adviceInputs is not null && App.Settings.AdvisorOnStart && _adviceStatsRuns != App.Settings.StatsRuns) _ = AdviseQuietlyAsync();
    }

    private void DoAction(QuickFinding f)
    {
        switch (f.Action)
        {
            case QuickAction.OpenCleaner:
                _main.Navigate(_main.Cleaner);
                if (_main.Cleaner.AnalyzeCommand.CanExecute(null)) _main.Cleaner.AnalyzeCommand.Execute(null);
                break;
            case QuickAction.OpenTools:
                _main.Navigate(_main.Tools);
                break;
            case QuickAction.OpenLargeFiles:
                if (f.Target is not null) _main.LargeFiles.RootPath = f.Target;
                _main.LargeFiles.MinSizeMb = 50;
                _main.Navigate(_main.LargeFiles);
                break;
            case QuickAction.OpenAnalyzer:
                if (f.Target is not null) _main.Analyzer.RootPath = f.Target;
                _main.Navigate(_main.Analyzer);
                break;
            case QuickAction.OpenFolder:
                if (f.Target is not null) Dialogs.OpenFolder(f.Target);
                break;
        }
    }

    private static string Forecast(string drive, long free)
    {
        var history = App.Settings.FreeSpaceHistory;
        var now = DateTime.UtcNow;
        if (DiskForecast.DaysUntilFull(history, drive, free, now) is not { } days) return "";
        double perDay = -(DiskForecast.BytesPerDay(history, drive, now) ?? 0);
        var when = days < 1.5 ? "about a day" : days < 60 ? $"about {days:0} days" : $"about {days / 30:0} months";
        return $"At the current pace (−{ByteSize.Format((long)perDay)} a day) it will be full in {when}.";
    }

    /// <summary>The disks are read in the background - one that has to spin up first must not freeze the window</summary>
    private async Task RefreshAsync(bool fresh)
    {
        ShowStats();
        IReadOnlyList<LocalDrive> drives;
        try { drives = await Task.Run(() => LocalDrives.Get(fresh)); }
        catch (Exception ex) { Log.Write("DRIVES " + ex.Message); return; }

        Drives.Clear();
        long total = 0, free = 0;
        foreach (var d in drives.Where(d => d.Ready))
        {
            Drives.Add(new DriveVm
            {
                Name = d.Name,
                Label = d.Label,
                Format = d.Format,
                TypeText = d.IsFixed ? "Local disk" : "Removable",
                Total = d.Total,
                Free = d.Free,
                ForecastText = Forecast(d.Letter, d.Free),
            });
            total += d.Total;
            free += d.Free;
        }

        var low = Drives.Where(d => d.IsLow).Select(d => d.Name.TrimEnd('\\')).ToList();
        Summary = low.Count > 0
            ? $"Drive {string.Join(", ", low)} is running out of space (less than 10 % free)."
            : $"Total free {ByteSize.Format(free)} of {ByteSize.Format(total)}.";
    }

    private void ShowStats()
    {
        var st = App.Settings;
        StatsText = st.StatsRuns == 0
            ? "Purgia has not deleted anything yet."
            : $"Purgia has freed {ByteSize.Format(st.StatsBytesFreed)} so far · {st.StatsFilesDeleted:N0} files · {st.StatsRuns} {Plural(st.StatsRuns, "cleanup", "cleanups", "cleanups")}" +
              (st.StatsLastRunUtc is { } last ? $" · last {last.ToLocalTime():d MMM yyyy HH:mm}" : "") +
              (App.LastAutoClean() is { Length: > 0 } auto ? $"\nAutomatic cleanup: {auto}" : "");
    }
}
