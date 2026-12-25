using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows.Input;
using Purgia.Core.Memory;
using Purgia.Core.Util;
using Purgia.Wpf.Services;

namespace Purgia.Wpf.ViewModels;

public partial class MemoryViewModel
{
    public ObservableCollection<MemoryProcRowVm> ReviewRows { get; } = new();
    public ICollectionView ReviewView { get; }
    public ObservableCollection<MemoryCategoryVm> Categories { get; } = new();

    public bool CleanWorkingSets { get => _cleanWorkingSets; set { if (SetProperty(ref _cleanWorkingSets, value)) UpdateSummary(); } }
    public bool CleanOwn { get => _cleanOwn; set { if (SetProperty(ref _cleanOwn, value)) UpdateSummary(); } }
    public bool CleanModified { get => _cleanModified; set { if (SetProperty(ref _cleanModified, value && CanUseSystemLists)) UpdateSummary(); } }
    public bool CleanStandby { get => _cleanStandby; set { if (SetProperty(ref _cleanStandby, value && CanUseSystemLists)) UpdateSummary(); } }

    // deep cleaning (administrator)
    public bool CanFlushFileCache => _engine.CanFlushFileCache;
    public bool CanCombinePages => _engine.CanCombinePages;
    public bool CanFlushRegistry => _engine.CanFlushRegistry;
    public string DeepHint => _engine.IsAdmin ? "" : "Deep cleaning needs administrator rights - use \"Run as administrator\" at the bottom left.";

    public bool DeepAllWorkingSets { get => _deepAllWorkingSets; set { if (SetProperty(ref _deepAllWorkingSets, value && CanUseSystemLists)) UpdateSummary(); } }
    public bool DeepFullStandby { get => _deepFullStandby; set { if (SetProperty(ref _deepFullStandby, value && CanUseSystemLists)) UpdateSummary(); } }
    public bool DeepFileCache { get => _deepFileCache; set { if (SetProperty(ref _deepFileCache, value && CanFlushFileCache)) UpdateSummary(); } }
    public bool DeepCombine { get => _deepCombine; set { if (SetProperty(ref _deepCombine, value && CanCombinePages)) UpdateSummary(); } }
    public bool DeepRegistry { get => _deepRegistry; set { if (SetProperty(ref _deepRegistry, value && CanFlushRegistry)) UpdateSummary(); } }

    public string SelectionText { get => _selectionText; private set => SetProperty(ref _selectionText, value); }
    public string ReviewHint { get => _reviewHint; private set => SetProperty(ref _reviewHint, value); }

    public ICommand RefreshReviewCommand { get; }
    public ICommand SelectSafeCommand { get; }
    public ICommand ClearSelectionCommand { get; }
    public ICommand ConfirmCleanCommand { get; }

    /// <summary>The overview buttons only prepare the selection - cleaning needs the confirmations on the review tab</summary>
    private async Task PrepareCleanAsync(bool deep)
    {
        await RefreshReviewAsync();
        if (!_engine.KnowsIdle) return; // cancelled while it watched the programs
        SetAll(true);
        CleanWorkingSets = true;
        CleanOwn = true;
        CleanModified = deep && CanUseSystemLists;
        CleanStandby = deep && CanUseSystemLists;
        DeepAllWorkingSets = DeepFullStandby = DeepFileCache = DeepCombine = DeepRegistry = false;
        SelectedTab = 1;
        ReviewHint = "Check the selected applications and data, then press \"Confirm and clean\".";
    }

    /// <summary>Like "Optimize for speed" plus every deep operation this PC supports - still only a selection to confirm</summary>
    private async Task PrepareDeepCleanAsync()
    {
        await PrepareCleanAsync(deep: true);
        if (!_engine.KnowsIdle) return;
        DeepAllWorkingSets = DeepFullStandby = DeepFileCache = DeepCombine = DeepRegistry = true;
        ReviewHint = "Deep cleaning is selected. Afterwards Windows and applications load their data from disk again - the PC can be slower for a minute or two. Best before a game or a heavy program, not in the middle of work.";
    }

    private async Task RefreshReviewAsync()
    {
        if (!_engine.KnowsIdle && !IsBusy)
        {
            await RunBusyAsync("Finding out which programs are idle, this takes a few seconds…", _engine.WatchAsync);
            if (_engine.KnowsIdle) StatusText = "";
        }
        var snapshot = await Task.Run(() => { _engine.Scan(); return _engine.Snapshot(); });
        _suspendSummary = true;
        ReviewRows.Clear();
        foreach (var s in snapshot.Where(s => s.State != ProcState.Small))
            ReviewRows.Add(new MemoryProcRowVm(s, _checked.Contains(s.Key), OnRowChecked));
        _checked.IntersectWith(ReviewRows.Where(r => r.IsChecked).Select(r => r.Key));
        _suspendSummary = false;
        _reviewLoaded = true;
        UpdateSummary();
    }

    private void OnRowChecked()
    {
        if (_suspendSummary) return;
        _checked.Clear();
        foreach (var r in ReviewRows.Where(r => r.IsChecked)) _checked.Add(r.Key);
        UpdateSummary();
    }

    private void SetCategory(MemoryCategoryVm category, bool on)
    {
        _suspendSummary = true;
        foreach (var r in ReviewRows.Where(r => r.Category == category.Name)) r.SetCheckedSilently(on);
        _suspendSummary = false;
        OnRowChecked();
    }

    private void SetAll(bool on)
    {
        _suspendSummary = true;
        foreach (var r in ReviewRows) r.SetCheckedSilently(on);
        _suspendSummary = false;
        OnRowChecked();
    }

    private void UpdateSummary()
    {
        foreach (var c in Categories) c.Refresh(ReviewRows.Where(r => r.Category == c.Name).ToList());
        var sel = ReviewRows.Where(r => r.IsChecked && !r.IsProtected).ToList();
        SelectionText = $"Selected: {sel.Count} {Plural(sel.Count, "process", "processes", "processes")}, about {ByteSize.Format(sel.Sum(r => r.WorkingSet))}   |   " +
                        "Data: " + MemoryReport.Describe(ChosenOptions());
    }

    private MemoryCleanOptions ChosenOptions() => new()
    {
        WorkingSets = CleanWorkingSets, OwnMemory = CleanOwn, ModifiedList = CleanModified, StandbyList = CleanStandby,
        AllWorkingSets = DeepAllWorkingSets, FullStandbyList = DeepFullStandby, FileCache = DeepFileCache,
        CombinePages = DeepCombine, RegistryCache = DeepRegistry,
    };

    private async Task ConfirmCleanAsync()
    {
        var o = ChosenOptions();
        if (!o.Any) { Dialogs.Info("No data type is ticked."); return; }
        var selected = o.WorkingSets ? ReviewRows.Where(r => r.IsChecked).Select(r => r.Key).ToHashSet() : new HashSet<string>();
        if (o.WorkingSets && selected.Count == 0)
        {
            Dialogs.Info("No application is ticked. Tick applications or untick \"Application working sets\".");
            return;
        }

        await Task.Run(_engine.Scan);
        var checks = _engine.Preflight(o, selected);
        var question = MemoryReport.Question(SelectionText, checks, o);
        if (MemoryReport.IsBlocked(checks))
        {
            AppendLog("[SAFETY] Cleaning blocked by the safety checks.");
            Dialogs.Error(question, "Cleaning blocked");
            return;
        }
        if (!Dialogs.Confirm(question, "Confirm cleaning (1/2)"))
        {
            AppendLog("[SAFETY] Cleaning cancelled (confirmation 1/2).");
            return;
        }
        if (!Dialogs.Confirm("Do you want to clean the RAM memory?", "Confirm cleaning (2/2)"))
        {
            AppendLog("[SAFETY] Cleaning cancelled (confirmation 2/2).");
            return;
        }
        o.Confirmed = true;

        var before = MemoryCleaner.GetStatus();
        SweepResult? r = null;
        await RunBusyAsync("Cleaning memory...", async ct =>
        {
            r = await Task.Run(() => _engine.Sweep(o, selected, ct));
            await Task.Delay(400, CancellationToken.None); // let Windows update the free memory figure
        });
        if (r is null) return;
        if (r.Aborted)
        {
            StatusText = ReviewHint = "Cleaning aborted: " + r.AbortReason;
            Dialogs.Error(StatusText, "Cleaning aborted");
            return;
        }

        var after = MemoryCleaner.GetStatus();
        long gain = (long)after.AvailPhys - (long)before.AvailPhys;
        _sessionFreed += r.FreedBytes + r.OwnFreed;
        _sessionRuns++;
        ActivityStore.Count(ActivityCounter.MemoryCleanings);
        ActivityStore.Count(ActivityCounter.MemoryReleased, r.FreedBytes + r.OwnFreed);
        ShowReport(r, before, after, gain);
        string msg = MemoryReport.Result(r, gain);
        StatusText = ReviewHint = msg;
        AppendLog(msg);
        LiveLog.Done("Memory: " + msg);
        Log.Write(MemoryReport.LogLine(r, gain));
        await RefreshReviewAsync();
        SelectedTab = 3;
    }
}
