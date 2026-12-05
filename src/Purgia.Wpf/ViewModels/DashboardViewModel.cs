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

public sealed class DashboardViewModel : PageViewModel
{
    private readonly MainViewModel _main;
    private string _summary = "";
    private string _quickSummary = "Finds out in a few seconds where space can be freed fastest. Deletes nothing.";
    private readonly FinderProgress _quickProgress = new();

    public DashboardViewModel(MainViewModel main)
    {
        _main = main;
        RefreshCommand = new RelayCommand(Refresh);
        QuickCleanCommand = new RelayCommand(() =>
        {
            _main.Navigate(_main.Cleaner);
            if (_main.Cleaner.AnalyzeCommand.CanExecute(null)) _main.Cleaner.AnalyzeCommand.Execute(null);
        });
        GoAnalyzerCommand = new RelayCommand(p =>
        {
            if (p is DriveVm d) _main.Analyzer.RootPath = d.Name;
            _main.Navigate(_main.Analyzer);
        });
        GoLargeFilesCommand = new RelayCommand(() => _main.Navigate(_main.LargeFiles));
        GoProjectsCommand = new RelayCommand(() => _main.Navigate(_main.Projects));
        GoDuplicatesCommand = new RelayCommand(() => _main.Navigate(_main.Duplicates));
        GoToolsCommand = new RelayCommand(() => _main.Navigate(_main.Tools));
        QuickCheckCommand = new AsyncCommand(QuickCheckAsync, () => IsIdle);
        HealthCheckCommand = new AsyncCommand(HealthCheckAsync, () => IsIdle);
        Refresh();
    }

    public override string Title => "Overview";
    public override string Glyph => "";

    public ObservableCollection<DriveVm> Drives { get; } = new();
    public ObservableCollection<QuickFindingVm> Findings { get; } = new();
    public string QuickSummary { get => _quickSummary; private set => SetProperty(ref _quickSummary, value); }

    private string _statsText = "";
    public string StatsText { get => _statsText; private set => SetProperty(ref _statsText, value); }
    public ICommand QuickCheckCommand { get; }
    public ICommand HealthCheckCommand { get; }

    // ------------------------------------------------------------------ PC health check
    private int? _healthScore;
    private string _healthGrade = "";
    private string _healthSummary = "Checks free space, junk files, startup programs, disk health and outdated programs, and gives the PC a score.";
    public int? HealthScoreValue { get => _healthScore; private set { if (SetProperty(ref _healthScore, value)) { OnPropertyChanged(nameof(HealthScoreText)); OnPropertyChanged(nameof(HealthLevelKey)); OnPropertyChanged(nameof(HasHealthScore)); } } }
    public string HealthScoreText => HealthScoreValue?.ToString() ?? "–";
    public bool HasHealthScore => HealthScoreValue is not null;
    public string HealthLevelKey => HealthScoreValue switch { null => "unknown", >= 75 => "ok", >= 50 => "warn", _ => "bad" };
    public string HealthGrade { get => _healthGrade; private set => SetProperty(ref _healthGrade, value); }
    public string HealthSummary { get => _healthSummary; private set => SetProperty(ref _healthSummary, value); }
    public ObservableCollection<HealthItemVm> HealthItems { get; } = new();
    private string _healthPhase = "";

    private async Task HealthCheckAsync()
    {
        HealthItems.Clear();
        HealthScoreValue = null;
        HealthGrade = "";
        var opt = new CleanOptions { TempMinAgeHours = App.Settings.TempMinAgeHours, Exclusions = App.Settings.Exclusions.ToList() };
        var rules = App.Settings.CustomRules.ToList();

        await RunBusyAsync("PC health check…", async ct =>
        {
            LiveLog.Section("PC health check");
            _healthPhase = "junk files, startup, disks and programs";

            var junkTask = Task.Run(() => CategoryCatalog.Build(rules)
                .Where(c => c.Kind == CategoryKind.Files && c.DefaultEnabled)
                .Sum(c => CleanEngine.Scan(c, opt, ct).TotalBytes), ct);
            var startupTask = Task.Run(() =>
            {
                try { return (int?)StartupManager.List().Count(x => x.Enabled); }
                catch (Exception ex) { LiveLog.Warn("Startup programs: " + ex.Message); return null; }
            }, ct);
            var diskTask = WithTimeout(async t =>
            {
                var disks = await DiskHealth.QueryAsync(t);
                var levels = disks.Select(HealthScore.DiskLevel).ToList();
                return levels.Count == 0 ? 3 : levels.Any(l => l < 3) ? levels.Where(l => l < 3).Max() : 3;
            }, TimeSpan.FromSeconds(40), ct);
            var updatesTask = WithTimeout(async t =>
            {
                var r = await SoftwareUpdates.CheckAsync(t);
                return r.Error is null ? r.Items.Count : (int?)null;
            }, TimeSpan.FromSeconds(90), ct);

            await Task.WhenAll(junkTask, startupTask, diskTask, updatesTask);

            var sysRoot = System.IO.Path.GetPathRoot(Environment.GetFolderPath(Environment.SpecialFolder.Windows)) ?? @"C:\";
            var sys = new DriveInfo(sysRoot);
            var lowOthers = Drives.Where(d => d.IsLow && !d.Name.Equals(sys.Name, StringComparison.OrdinalIgnoreCase)).Select(d => d.Name.TrimEnd('\\')).ToList();
            var report = HealthScore.Evaluate(new HealthInputs
            {
                SystemDrive = sys.Name.TrimEnd('\\'),
                SystemTotalBytes = sys.TotalSize,
                SystemFreeBytes = sys.AvailableFreeSpace,
                JunkBytes = junkTask.Result,
                StartupEnabled = startupTask.Result,
                WorstDiskLevel = diskTask.Result,
                OutdatedApps = updatesTask.Result,
                LastCleanUtc = App.Settings.StatsLastRunUtc,
                OtherLowDrives = lowOthers,
            }, DateTime.UtcNow);

            foreach (var item in report.Items)
            {
                HealthItems.Add(new HealthItemVm { Item = item, ActionCommand = new RelayCommand(() => DoHealthAction(item.Action)) });
                LiveLog.Add(item.Level switch { HealthLevel.Good => LiveKind.Done, HealthLevel.Unknown => LiveKind.Info, _ => LiveKind.Warning }, $"{item.Title} · {item.Detail}");
            }
            HealthScoreValue = report.Score;
            HealthGrade = report.Grade;
            int issues = report.Items.Count(x => x.Level is HealthLevel.Warning or HealthLevel.Bad);
            HealthSummary = issues == 0 ? "Everything looks good." : $"{issues} {(issues == 1 ? "thing" : "things")} to improve – the steps are below.";
            LiveLog.Done($"Health score {report.Score}/100 – {report.Grade}");
            StatusText = $"PC health: {report.Score}/100 ({report.Grade}).";
        },
        () => _healthPhase);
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
    public ICommand QuickCleanCommand { get; }
    public ICommand GoAnalyzerCommand { get; }
    public ICommand GoLargeFilesCommand { get; }
    public ICommand GoProjectsCommand { get; }
    public ICommand GoDuplicatesCommand { get; }
    public ICommand GoToolsCommand { get; }

    public override void OnActivated() => Refresh();

    private async Task QuickCheckAsync()
    {
        Findings.Clear();
        var p = _quickProgress;
        p.Processed = 0; p.Total = 0; p.Phase = ""; p.CurrentPath = "";
        var opt = new CleanOptions { TempMinAgeHours = App.Settings.TempMinAgeHours, Exclusions = App.Settings.Exclusions.ToList() };

        await RunBusyAsync("Quick check…", async ct =>
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var list = await Task.Run(() => QuickCheck.Run(opt, p, ct), ct);
            foreach (var f in list) Findings.Add(new QuickFindingVm { Finding = f, ActionCommand = new RelayCommand(() => DoAction(f)) });
            long reclaim = QuickCheck.Reclaimable(list);
            QuickSummary = list.Count == 0
                ? "Nothing significant found – the disk is in good shape."
                : $"About {ByteSize.Format(reclaim)} can be freed right away.";
            StatusText = $"Quick check finished in {sw.Elapsed.TotalSeconds:0.0} s.";
            Refresh();
        },
        () => $"{p.Phase} · {p.CurrentPath}",
        () => p.Total > 0 ? (double)p.Processed / p.Total : null);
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

    private void Refresh()
    {
        Drives.Clear();
        long total = 0, free = 0;
        foreach (var d in DriveInfo.GetDrives())
        {
            try
            {
                if (!d.IsReady || d.DriveType is not (DriveType.Fixed or DriveType.Removable)) continue;
                var vm = new DriveVm
                {
                    Name = d.Name,
                    Label = d.VolumeLabel,
                    Format = d.DriveFormat,
                    TypeText = d.DriveType == DriveType.Removable ? "Removable" : "Local disk",
                    Total = d.TotalSize,
                    Free = d.AvailableFreeSpace,
                    ForecastText = Forecast(d.Name[..2], d.AvailableFreeSpace),
                };
                Drives.Add(vm);
                total += vm.Total;
                free += vm.Free;
            }
            catch { /* the drive was just disconnected */ }
        }

        var st = App.Settings;
        StatsText = st.StatsRuns == 0
            ? "Purgia has not deleted anything yet."
            : $"Purgia has freed {ByteSize.Format(st.StatsBytesFreed)} so far · {st.StatsFilesDeleted:N0} files · {st.StatsRuns} {Plural(st.StatsRuns, "cleanup", "cleanups", "cleanups")}" +
              (st.StatsLastRunUtc is { } last ? $" · last {last.ToLocalTime():d MMM yyyy HH:mm}" : "") +
              (string.IsNullOrEmpty(st.LastAutoCleanText) ? "" : $"\nAutomatic cleanup: {st.LastAutoCleanText}");

        var low = Drives.Where(d => d.IsLow).Select(d => d.Name.TrimEnd('\\')).ToList();
        Summary = low.Count > 0
            ? $"Drive {string.Join(", ", low)} is running out of space (less than 10 % free)."
            : $"Total free {ByteSize.Format(free)} of {ByteSize.Format(total)}.";
    }
}
