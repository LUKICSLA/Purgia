using System.Collections.ObjectModel;
using System.Windows.Input;
using Purgia.Core.Analysis;
using Purgia.Core.Cleaning;
using Purgia.Core.IO;
using Purgia.Core.SystemTools;
using Purgia.Core.Util;
using Purgia.Wpf.Mvvm;
using Purgia.Wpf.Services;

namespace Purgia.Wpf.ViewModels;

public sealed record PlanDriveVm(string Name, long Total, long Free, string Label)
{
    public override string ToString() => $"{Name.TrimEnd('\\')} {(Label.Length > 0 ? Label + " " : "")}– {ByteSize.Format(Free)} free";
}

public sealed class PlanStepVm : ObservableObject
{
    private readonly Action _onChanged;
    private bool _isChecked;

    public PlanStepVm(PlanStep step, bool needed, ICommand openCommand, Action onChanged)
    {
        Step = step;
        IsNeeded = needed;
        OpenCommand = openCommand;
        _onChanged = onChanged;
        _isChecked = needed && step.RunsHere;
    }

    public PlanStep Step { get; }
    /// <summary>Part of the shortest way to the goal</summary>
    public bool IsNeeded { get; }
    public string Title => Step.Title;
    public string Detail => Step.Detail;
    public string SizeText => ByteSize.Format(Step.Bytes);
    public bool RunsHere => Step.RunsHere;
    public bool OpensPage => !Step.RunsHere;
    public bool IsChecked { get => _isChecked; set { if (SetProperty(ref _isChecked, value)) _onChanged(); } }
    public ICommand OpenCommand { get; }
    public string OpenText => Step.Action switch
    {
        PlanAction.DownloadsTidy => "Review downloads",
        PlanAction.Projects => "Review projects",
        PlanAction.CloudFiles => "Open Cloud files",
        PlanAction.LargeFiles => "Review large files",
        _ => "Open System tools",
    };
    public string RiskText => Step.ComesBack ? "Safe, but comes back" : Step.Risk switch
    {
        PlanRisk.Safe => "Safe",
        PlanRisk.Review => "Take a look first",
        _ => "Your decision",
    };
    public string RiskKey => Step.Risk switch { PlanRisk.Safe => "ok", PlanRisk.Review => "info", _ => "warn" };
}

/// <summary>"I need 30 GB on C:" – finds the least risky steps that are enough and follows the real free space until the goal is reached</summary>
public sealed class FreeSpaceViewModel : PageViewModel
{
    private const long GB = 1L << 30;
    private readonly MainViewModel _main;
    private readonly FinderProgress _progress = new();
    private PlanDriveVm? _drive;
    private string? _wanted;
    private int _goalGb = 10;
    private bool _goalIsMine;
    private string _summary = "Choose how much space you need and click Make a plan. Purgia only measures, nothing is deleted.";
    private string _selectionText = "";
    private bool _hasPlan;
    private string _planDrive = "";
    private long _planGoal, _planFree, _freedNow;

    public FreeSpaceViewModel(MainViewModel main)
    {
        _main = main;
        PlanCommand = new AsyncCommand(PlanAsync, () => IsIdle && Drive is not null);
        RunCommand = new AsyncCommand(RunAsync, () => IsIdle && Steps.Any(s => s.RunsHere && s.IsChecked));
        AnalyzerCommand = new RelayCommand(() => { if (Drive is { } d) _main.Analyzer.RootPath = d.Name; _main.Navigate(_main.Analyzer); });
        DuplicatesCommand = new RelayCommand(() => _main.Navigate(_main.Duplicates));
        CompressionCommand = new RelayCommand(() => _main.Navigate(_main.Compression));
        MoverCommand = new RelayCommand(() => _main.Navigate(_main.FolderMover));
        AppsCommand = new RelayCommand(() => _main.Navigate(_main.Apps));
    }

    public override string Title => "Free up space";
    public override string Glyph => "\uE74C"; // four boxes

    public ObservableCollection<PlanDriveVm> Drives { get; } = new();
    public ObservableCollection<PlanStepVm> Steps { get; } = new();

    public PlanDriveVm? Drive
    {
        get => _drive;
        set
        {
            if (!SetProperty(ref _drive, value) || value is null || _goalIsMine) return;
            _goalGb = SpacePlan.SuggestGb(value.Total, value.Free);
            OnPropertyChanged(nameof(GoalGb));
        }
    }

    public int GoalGb
    {
        get => _goalGb;
        set { _goalIsMine = true; SetProperty(ref _goalGb, Math.Clamp(value, 1, 10_000)); }
    }

    public string Summary { get => _summary; private set => SetProperty(ref _summary, value); }
    public string SelectionText { get => _selectionText; private set => SetProperty(ref _selectionText, value); }
    public bool HasPlan { get => _hasPlan; private set => SetProperty(ref _hasPlan, value); }

    /// <summary>How far the drive really got since the plan was made (0-1)</summary>
    public double GoalShare => _planGoal <= 0 ? 0 : Math.Clamp((double)_freedNow / _planGoal, 0, 1);
    public string GoalText => _planGoal <= 0 ? "" : $"{ByteSize.Format(Math.Max(0, _freedNow))} of {ByteSize.Format(_planGoal)} freed";

    public ICommand PlanCommand { get; }
    public ICommand RunCommand { get; }
    public ICommand AnalyzerCommand { get; }
    public ICommand DuplicatesCommand { get; }
    public ICommand CompressionCommand { get; }
    public ICommand MoverCommand { get; }
    public ICommand AppsCommand { get; }

    /// <summary>Drive chosen on another page</summary>
    public void SelectDrive(string? name)
    {
        _wanted = name;
        ChooseWanted();
    }

    private void ChooseWanted()
    {
        if (_wanted is null || Drives.FirstOrDefault(d => d.Name.Equals(_wanted, StringComparison.OrdinalIgnoreCase)) is not { } d) return;
        _wanted = null;
        Drive = d;
    }

    /// <summary>Back from another page – the free space has probably changed</summary>
    public override void OnActivated() => _ = RefreshAsync();

    private async Task RefreshAsync()
    {
        IReadOnlyList<LocalDrive> drives;
        try { drives = await Task.Run(() => LocalDrives.Get(fresh: true)); }
        catch (Exception ex) { Log.Write("DRIVES " + ex.Message); return; }

        var keep = Drive?.Name ?? Path.GetPathRoot(Environment.GetFolderPath(Environment.SpecialFolder.Windows));
        var list = drives.Where(d => d.Ready && d.IsFixed && d.Total > 0).Select(d => new PlanDriveVm(d.Name, d.Total, d.Free, d.Label)).ToList();
        Drives.Clear();
        foreach (var d in list) Drives.Add(d);
        Drive = Drives.FirstOrDefault(d => d.Name.Equals(keep, StringComparison.OrdinalIgnoreCase)) ?? Drives.FirstOrDefault();
        ChooseWanted();
        if (_planGoal > 0 && list.FirstOrDefault(d => d.Name == _planDrive) is { } planned)
        {
            ShowProgress(planned.Free);
            await RefreshBinAsync();
        }
    }

    /// <summary>The other pages move files to the Recycle Bin – the space is free only after it is emptied</summary>
    private async Task RefreshBinAsync()
    {
        if (IsBusy) return;
        var drive = _planDrive;
        var (bytes, items) = await Task.Run(() => Deleter.QueryRecycleBin(drive));
        if (IsBusy || !HasPlan || drive != _planDrive) return;
        var old = Steps.FirstOrDefault(s => s.Step.Action == PlanAction.EmptyBin);
        if (old?.Step.Bytes == bytes || old is null && bytes < SpacePlan.MinStep) return;
        if (old is not null) Steps.Remove(old);
        if (bytes > 0)
        {
            var step = SpacePlan.BinStep(bytes, items);
            Steps.Insert(0, new PlanStepVm(step, GoalShare < 1, new RelayCommand(() => { }), UpdateSelection) { IsChecked = old?.IsChecked == true });
        }
        UpdateSelection();
    }

    private void ShowProgress(long freeNow)
    {
        _freedNow = freeNow - _planFree;
        OnPropertyChanged(nameof(GoalShare));
        OnPropertyChanged(nameof(GoalText));
    }

    private static Task<long> ReadFreeAsync(string drive) => Task.Run(() => new DriveInfo(drive).AvailableFreeSpace);

    private async Task PlanAsync()
    {
        if (Drive is not { } drive) return;
        long goal = GoalGb * GB;
        _goalIsMine = true; // a planned goal stays, also when the free space changes
        App.ReloadSettings();
        var s = App.Settings;
        var options = new CleanOptions { TempMinAgeHours = s.TempMinAgeHours, Exclusions = s.Exclusions.ToList() };
        var selection = new Dictionary<string, bool>(s.CategorySelection);
        var rules = s.CustomRules.ToList();
        bool learn = s.AdvisorLearn, elevated = _main.IsAdmin;

        Steps.Clear();
        HasPlan = false;
        UpdateSelection();
        await RunBusyAsync($"Looking for {GoalGb} GB on {drive.Name.TrimEnd('\\')}…", async ct =>
        {
            long free = await ReadFreeAsync(drive.Name);
            var plan = await Task.Run(() =>
            {
                var memory = learn ? AdvisorStore.Load() : new AdvisorMemory();
                var found = SpacePlan.Find(drive.Name, goal, options, selection, CategoryCatalog.Build(rules), memory,
                    () => InstalledApps.List().Select(a => a.Name), elevated, _progress, ct);
                return SpacePlan.Build(found, goal);
            }, ct);

            (_planDrive, _planGoal, _planFree) = (drive.Name, goal, free);
            ShowProgress(free);
            foreach (var step in plan.Steps)
                Steps.Add(new PlanStepVm(step, plan.Needed.Contains(step.Id), new RelayCommand(() => Open(step)), UpdateSelection));
            HasPlan = true;
            UpdateSelection();

            long enough = plan.Steps.Where(x => plan.Needed.Contains(x.Id)).Sum(x => x.Bytes);
            bool onlySafe = plan.Steps.Where(x => plan.Needed.Contains(x.Id)).All(x => x.Risk == PlanRisk.Safe);
            Summary = plan.Steps.Count == 0
                    ? "Purgia found nothing worth removing on this drive. The pages below can still help."
                : plan.Missing > 0
                    ? $"All steps together free about {ByteSize.Format(plan.Total)} – {ByteSize.Format(plan.Missing)} short of the goal. The pages below can find more."
                : $"The steps marked “needed” free about {ByteSize.Format(enough)}, which is enough." + (onlySafe ? " All of them are safe." : " They go from the safest to the ones only you can decide.");
            if (!elevated) Summary += " As administrator Purgia can also clean the Windows folders.";
            StatusText = "The plan is ready.";
        },
        () => $"{_progress.Phase} · {_progress.CurrentPath}");
    }

    private void UpdateSelection()
    {
        var ticked = Steps.Where(s => s.RunsHere && s.IsChecked).ToList();
        SelectionText = ticked.Count == 0 ? "" : $"Selected: {ByteSize.Format(ticked.Sum(s => s.Step.Bytes))}";
        CommandManager.InvalidateRequerySuggested();
    }

    /// <summary>Does the ticked steps and then measures what the drive really gained</summary>
    private async Task RunAsync()
    {
        var ticked = Steps.Where(s => s.RunsHere && s.IsChecked).ToList();
        if (ticked.Count == 0) return;
        // emptying the Recycle Bin cannot be undone, so it is confirmed even when confirmations are off
        if ((App.Settings.ConfirmBeforeDelete || ticked.Any(t => t.Step.Risk != PlanRisk.Safe)) &&
            !Dialogs.Confirm($"Do these steps on {_planDrive.TrimEnd('\\')} now?\n\n" + string.Join("\n", ticked.Select(t => $"•  {t.Title} ({t.SizeText})")) +
                             "\n\nThe files are deleted permanently.", "Free up space"))
            return;

        App.ReloadSettings(); // another window may have added an exclusion
        var options = new CleanOptions { TempMinAgeHours = App.Settings.TempMinAgeHours, Exclusions = App.Settings.Exclusions.ToList() };
        var total = new DeleteResult();
        var errors = new List<string>();
        string drive = _planDrive;
        await RunBusyAsync("Freeing space…", async ct =>
        {
            long before = await ReadFreeAsync(drive);
            foreach (var step in ticked)
            {
                await Task.Run(() => RunStep(step.Step, drive, options, total, errors, ct), ct);
                Steps.Remove(step);
            }
            long after = await ReadFreeAsync(drive);
            ShowProgress(after);
            Summary = $"The drive has {ByteSize.Format(Math.Max(0, after - before))} more free space, {ByteSize.Format(after)} in total." +
                      (total.FilesFailed > 0 ? $" {total.FilesFailed:N0} files are in use and were skipped." : "") +
                      (GoalShare >= 1 ? " The goal is reached." : Steps.Count > 0 ? " Continue with the remaining steps." : " The pages below can find more.");
            StatusText = "Done.";
        }, () => _progress.CurrentPath);
        App.AddStats(total.BytesFreed, total.NewlyDeleted);
        UpdateSelection();
        if (errors.Count > 0) Dialogs.Info(string.Join("\n", errors));
    }

    private void RunStep(PlanStep step, string drive, CleanOptions options, DeleteResult total, List<string> errors, CancellationToken ct)
    {
        if (step.Action == PlanAction.EmptyBin)
        {
            var (bytes, items) = Deleter.QueryRecycleBin(drive);
            if (Deleter.EmptyRecycleBin(out var error, drive))
            {
                total.BytesFreed += bytes;
                total.FilesDeleted += items;
                total.BinItems += items;
            }
            else errors.Add("Recycle Bin: " + error);
            return;
        }
        foreach (var c in step.Categories)
        {
            ct.ThrowIfCancellationRequested();
            var scan = CleanEngine.Scan(c, options, ct, d => _progress.CurrentPath = d); // the plan only counted, and some time has passed
            var r = new DeleteResult();
            try { CleanEngine.Clean(scan, options, ct, f => _progress.CurrentPath = f, r); }
            finally { total.Merge(r); }
        }
    }

    private void Open(PlanStep step)
    {
        switch (step.Action)
        {
            case PlanAction.DownloadsTidy: Show(_main.DownloadsTidy, step.Target, () => _main.DownloadsTidy.RootPath = step.Target!, _main.DownloadsTidy.FindCommand); break;
            case PlanAction.Projects: Show(_main.Projects, step.Target, () => _main.Projects.RootPath = step.Target!, _main.Projects.FindCommand); break;
            case PlanAction.LargeFiles:
                Show(_main.LargeFiles, step.Target, () => { _main.LargeFiles.RootPath = step.Target!; _main.LargeFiles.MinSizeMb = 100; }, _main.LargeFiles.FindCommand);
                break;
            case PlanAction.CloudFiles: Show(_main.CloudFiles, null, null, _main.CloudFiles.ScanCommand); break;
            default: _main.Navigate(_main.Tools); break;
        }
    }

    /// <summary>Opens the page and starts its search right away, so the user sees what the step is about</summary>
    private void Show(PageViewModel page, string? target, Action? prepare, ICommand search)
    {
        if (page.IsIdle && target is not null) prepare?.Invoke();
        _main.Navigate(page);
        if (search.CanExecute(null)) search.Execute(null);
    }
}
