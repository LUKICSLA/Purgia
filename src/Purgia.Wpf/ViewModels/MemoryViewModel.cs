using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Text;
using System.Windows;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Threading;
using Purgia.Core.Memory;
using Purgia.Core.Util;
using Purgia.Wpf.Mvvm;
using Purgia.Wpf.Services;

namespace Purgia.Wpf.ViewModels;

/// <summary>One process in the review list or the process list</summary>
public sealed class MemoryProcRowVm : ObservableObject
{
    private ProcSnapshot _data;
    private bool _isChecked;
    private readonly Action? _onChecked;

    public MemoryProcRowVm(ProcSnapshot data, bool isChecked = false, Action? onChecked = null)
    {
        _data = data;
        _isChecked = isChecked && !data.IsProtected;
        _onChecked = onChecked;
    }

    public ProcSnapshot Data => _data;
    public string Key => _data.Key;
    public int Pid => _data.Pid;
    public string Name => _data.Name;
    public string Category => _data.Category;
    public int CategoryIndex => Array.IndexOf(ProcessCategories.Order, _data.Category);
    public long WorkingSet => _data.WorkingSet;
    public long Private => _data.Private;
    public double Cpu => _data.Cpu;
    public string CpuText => _data.CpuKnown ? _data.Cpu.ToString("F1") : "-";
    public bool IsProtected => _data.IsProtected;
    public bool IsHard => _data.Hard;
    public bool HasWarning => _data.Warning.Length > 0;
    /// <summary>Warnings first in the process list</summary>
    public int WarningRank => HasWarning ? 1 : 0;
    public string Status => HasWarning ? _data.Warning
        : _data.State switch
        {
            ProcState.Protected => "Protected - " + _data.Reason,
            ProcState.Small => "Small (ignored)",
            _ => "Candidate for cleaning",
        };
    public string Detail => "WS (working set) = the part of the process memory that is in RAM right now. Cleaning lowers it; the data stays and Windows loads it back when needed.\n\n" + _data.Detail();

    public bool IsChecked
    {
        get => _isChecked;
        set
        {
            if (value && IsProtected) value = false;
            if (SetProperty(ref _isChecked, value)) _onChecked?.Invoke();
        }
    }

    public void SetCheckedSilently(bool v)
    {
        v &= !IsProtected;
        if (_isChecked == v) return;
        _isChecked = v;
        OnPropertyChanged(nameof(IsChecked));
    }

    public void Update(ProcSnapshot s)
    {
        _data = s;
        OnPropertyChanged(string.Empty); // every property may have changed
    }
}

/// <summary>A category of the review list; ticking it selects all of its unprotected processes</summary>
public sealed class MemoryCategoryVm(string name, Action<MemoryCategoryVm, bool> setAll) : ObservableObject
{
    private bool? _isChecked = false;
    private string _countText = "";

    public string Name { get; } = name;
    public string CountText { get => _countText; private set => SetProperty(ref _countText, value); }

    public bool? IsChecked
    {
        get => _isChecked;
        set => setAll(this, value == true);
    }

    public void Refresh(IReadOnlyCollection<MemoryProcRowVm> rows)
    {
        var selectable = rows.Where(r => !r.IsProtected).ToList();
        int on = selectable.Count(r => r.IsChecked);
        _isChecked = on == 0 ? false : on == selectable.Count ? true : null;
        OnPropertyChanged(nameof(IsChecked));
        CountText = rows.Count == 0 ? "" : $"{on} / {selectable.Count}";
    }
}

/// <summary>A row of the last cleaning report; the total row has no before / after values</summary>
public sealed record MemoryReportRowVm(string Name, string Category, string Pid, long? Before, long? After, long Freed, bool IsTotal);

/// <summary>RAM / VRAM monitor with safe, confirmed memory cleaning (mark and sweep)</summary>
public sealed class MemoryViewModel : PageViewModel
{
    private const int MaxLogChars = 200_000;

    private readonly MemoryCleaner _engine = new();
    private MemoryCounters? _counters;
    private readonly DispatcherTimer _timer;
    private readonly HashSet<string> _checked = new();
    private readonly Dictionary<string, MemoryProcRowVm> _processIndex = new();
    private readonly List<double> _history = new();
    private readonly StringBuilder _log = new();
    private bool _ticking, _reviewLoaded, _suspendSummary;
    private int _tick;
    private int _lastLevel = -1;
    private long _sessionFreed;
    private int _sessionRuns;

    private int _selectedTab;
    private double _ramUsedFraction, _freeFraction, _vramFraction;
    private int _ramLevel, _freeLevel, _vramLevel = -1, _pressureLevel;
    private string _ramUsedText = "", _freeText = "", _vramText = "", _commitText = "", _pressureText = "",
        _reclaimText = "", _standbyText = "", _countsText = "", _selectionText = "", _reviewHint = "", _reportSummary = "No cleaning yet.";
    private double[] _ramHistory = Array.Empty<double>();
    private bool _cleanWorkingSets = true, _cleanOwn = true, _cleanModified, _cleanStandby;
    private bool _deepAllWorkingSets, _deepFullStandby, _deepFileCache, _deepCombine, _deepRegistry;
    private MemoryProcRowVm? _selectedProcess;

    public MemoryViewModel()
    {
        _engine.Log = line => Application.Current?.Dispatcher.InvokeAsync(() => AppendLog(line));

        ReviewView = CollectionViewSource.GetDefaultView(ReviewRows);
        ReviewView.GroupDescriptions.Add(new PropertyGroupDescription(nameof(MemoryProcRowVm.Category)));
        ReviewView.SortDescriptions.Add(new SortDescription(nameof(MemoryProcRowVm.CategoryIndex), ListSortDirection.Ascending));
        ReviewView.SortDescriptions.Add(new SortDescription(nameof(MemoryProcRowVm.WorkingSet), ListSortDirection.Descending));
        foreach (var c in ProcessCategories.Order) Categories.Add(new MemoryCategoryVm(c, SetCategory));

        ProcessView = CollectionViewSource.GetDefaultView(ProcessRows);
        ProcessView.SortDescriptions.Add(new SortDescription(nameof(MemoryProcRowVm.WarningRank), ListSortDirection.Descending));
        ProcessView.SortDescriptions.Add(new SortDescription(nameof(MemoryProcRowVm.WorkingSet), ListSortDirection.Descending));

        CleanCommand = new AsyncCommand(() => PrepareCleanAsync(deep: false), () => IsIdle);
        OptimizeCommand = new AsyncCommand(() => PrepareCleanAsync(deep: true), () => IsIdle);
        DeepCleanCommand = new AsyncCommand(PrepareDeepCleanAsync, () => IsIdle && IsAdmin);
        RefreshReviewCommand = new AsyncCommand(RefreshReviewAsync, () => IsIdle);
        SelectSafeCommand = new RelayCommand(() => SetAll(true), () => IsIdle && ReviewRows.Count > 0);
        ClearSelectionCommand = new RelayCommand(() => SetAll(false), () => IsIdle && ReviewRows.Count > 0);
        ConfirmCleanCommand = new AsyncCommand(ConfirmCleanAsync, () => IsIdle);
        TrimSelectedCommand = new AsyncCommand(TrimSelectedAsync, () => IsIdle && SelectedProcess is { IsProtected: false });
        EndSelectedCommand = new AsyncCommand(EndSelectedAsync, () => IsIdle && SelectedProcess is { IsHard: false });
        ClearLogCommand = new RelayCommand(ClearLog, () => _log.Length > 0);

        _timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(1) };
        _timer.Tick += async (_, _) => await TickAsync();

        AppendLog("Administrator rights: " + (_engine.IsAdmin ? "yes" : "no (modified / standby list operations are disabled)"));
        UpdateSummary();
    }

    public override string Title => "Memory";
    public override string Glyph => ""; // chip

    public override void OnActivated()
    {
        if (_counters is null)
        {
            _counters = new MemoryCounters();
            if (!_counters.VramAvailable)
                AppendLog("[SYSTEM] VRAM monitoring is unavailable (needs Windows 10 1709 or newer and a WDDM 2.x graphics driver).");
        }
        _timer.Start();
        _ = TickAsync();
    }

    public override void OnDeactivated() => _timer.Stop();

    // ------------------------------------------------------------ tabs and overview

    /// <summary>0 = overview, 1 = review and clean, 2 = processes, 3 = report and log</summary>
    public int SelectedTab
    {
        get => _selectedTab;
        set
        {
            if (!SetProperty(ref _selectedTab, value)) return;
            if (value == 1 && !_reviewLoaded) _ = RefreshReviewAsync();
            if (value == 2) RefreshProcesses();
        }
    }

    public double RamUsedFraction { get => _ramUsedFraction; private set => SetProperty(ref _ramUsedFraction, value); }
    public string RamUsedText { get => _ramUsedText; private set => SetProperty(ref _ramUsedText, value); }
    /// <summary>0 = green, 1 = yellow, 2 = red</summary>
    public int RamLevel { get => _ramLevel; private set => SetProperty(ref _ramLevel, value); }
    public double FreeFraction { get => _freeFraction; private set => SetProperty(ref _freeFraction, value); }
    public string FreeText { get => _freeText; private set => SetProperty(ref _freeText, value); }
    public int FreeLevel { get => _freeLevel; private set => SetProperty(ref _freeLevel, value); }
    public double VramFraction { get => _vramFraction; private set => SetProperty(ref _vramFraction, value); }
    public string VramText { get => _vramText; private set => SetProperty(ref _vramText, value); }
    /// <summary>-1 = unknown (grey)</summary>
    public int VramLevel { get => _vramLevel; private set => SetProperty(ref _vramLevel, value); }
    public string CommitText { get => _commitText; private set => SetProperty(ref _commitText, value); }
    public int PressureLevel { get => _pressureLevel; private set => SetProperty(ref _pressureLevel, value); }
    public string PressureText { get => _pressureText; private set => SetProperty(ref _pressureText, value); }
    public string ReclaimText { get => _reclaimText; private set => SetProperty(ref _reclaimText, value); }
    public string StandbyText { get => _standbyText; private set => SetProperty(ref _standbyText, value); }
    public string CountsText { get => _countsText; private set => SetProperty(ref _countsText, value); }
    /// <summary>RAM usage of the last two minutes (0..1)</summary>
    public double[] RamHistory { get => _ramHistory; private set => SetProperty(ref _ramHistory, value); }

    public bool GuardEnabled
    {
        get => _engine.GuardEnabled;
        set
        {
            if (value == _engine.GuardEnabled) return;
            if (!value && !Dialogs.Confirm("Turn Memory Guard off?\n\nBusy, allocating and debugged processes are then no longer skipped, " +
                                           "and the identity check and the per-process cooldown are switched off. Trimming a busy application can make it stutter for a moment.",
                                           "Memory Guard"))
            {
                Application.Current?.Dispatcher.InvokeAsync(() => OnPropertyChanged(nameof(GuardEnabled)));
                return;
            }
            _engine.GuardEnabled = value;
            AppendLog("[GUARD] Memory Guard " + (value ? "on" : "OFF"));
            OnPropertyChanged(nameof(GuardEnabled));
        }
    }

    public bool IsAdmin => _engine.IsAdmin;
    public bool CanUseSystemLists => _engine.CanUseSystemLists;
    public string SystemListsHint => _engine.CanUseSystemLists ? ""
        : _engine.IsAdmin ? "The privilege for memory list operations could not be enabled."
        : "Needs administrator rights - use \"Run as administrator\" at the bottom left.";

    public ICommand CleanCommand { get; }
    public ICommand OptimizeCommand { get; }
    public ICommand DeepCleanCommand { get; }

    private static int LoadLevel(double used) => used < 0.6 ? 0 : used < 0.85 ? 1 : 2;
    private static string Gb(double bytes) => (bytes / (1L << 30)).ToString("F1");

    private async Task TickAsync()
    {
        if (_ticking) return;
        if (Application.Current?.MainWindow is not { IsVisible: true, WindowState: not WindowState.Minimized }) return;
        _ticking = true;
        try
        {
            bool scan = _tick++ % 2 == 0 && !IsBusy;
            var counters = _counters;
            var (status, vram, standby, snapshot, reclaim) = await Task.Run(() =>
            {
                var s = MemoryCleaner.GetStatus();
                long? vramUsed = null, standbyBytes = null;
                if (counters is not null) (vramUsed, standbyBytes) = counters.Read();
                if (scan) _engine.Scan();
                List<ProcSnapshot>? snap = scan ? _engine.Snapshot() : null;
                long reclaimable = scan ? _engine.EstimateReclaimable() : -1;
                return (s, vramUsed, standbyBytes, snap, reclaimable);
            });
            ApplyStatus(status, vram, standby);
            if (snapshot is not null)
            {
                ReclaimText = ByteSize.Format(reclaim);
                CountsText = $"{snapshot.Count(p => p.IsProtected)} / {snapshot.Count(p => p.State == ProcState.Candidate)} / {snapshot.Count(p => p.Warning.Length > 0)}";
                if (SelectedTab == 2) ApplyProcesses(snapshot);
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            Log.Write("MEMORY monitor: " + ex.Message);
        }
        finally { _ticking = false; }
    }

    private void ApplyStatus(MemoryStatus m, long? vramUsed, long? standby)
    {
        if (m.TotalPhys == 0) return;
        double used = (double)m.UsedPhys / m.TotalPhys, free = (double)m.AvailPhys / m.TotalPhys;
        RamUsedFraction = used;
        RamLevel = LoadLevel(used);
        RamUsedText = $"{Gb(m.UsedPhys)} / {Gb(m.TotalPhys)} GB  ({used * 100:F0} %)";
        FreeFraction = free;
        FreeLevel = free > 0.4 ? 0 : free > 0.15 ? 1 : 2;
        FreeText = $"{Gb(m.AvailPhys)} GB  ({free * 100:F0} %)";

        _history.Add(used);
        if (_history.Count > 120) _history.RemoveAt(0);
        RamHistory = _history.ToArray();

        int level = m.PressureLevel;
        PressureLevel = level;
        PressureText = level switch { 2 => "CRITICAL - OVERFLOW RISK", 1 => "HIGH MEMORY PRESSURE", _ => "MEMORY OK" };
        CommitText = $"{m.CommitPercent:F0} %  " + (level switch { 2 => "critical", 1 => "high", _ => "OK" });
        if (level != _lastLevel)
        {
            if (_lastLevel >= 0) AppendLog("[MONITOR] Memory pressure: " + (level switch { 2 => "CRITICAL", 1 => "HIGH", _ => "OK" }));
            _lastLevel = level;
        }

        long vramTotal = _counters?.VramTotal ?? 0;
        if (vramUsed is { } vu && vramTotal > 0)
        {
            double f = (double)vu / vramTotal;
            VramFraction = f;
            VramLevel = LoadLevel(f);
            VramText = $"{Gb(vu)} / {Gb(vramTotal)} GB  ({f * 100:F0} %)";
        }
        else
        {
            VramFraction = 0;
            VramLevel = -1;
            VramText = vramUsed is { } u ? $"used {Gb(u)} GB (total unknown)" : "GPU counters are not available";
        }
        StandbyText = standby is { } sb ? ByteSize.Format(sb) : "n/a";
    }

    // ------------------------------------------------------------ review and clean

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
        DeepAllWorkingSets = DeepFullStandby = DeepFileCache = DeepCombine = DeepRegistry = true;
        ReviewHint = "Deep cleaning is selected. Afterwards Windows and applications load their data from disk again - the PC can be slower for a minute or two. Best before a game or a heavy program, not in the middle of work.";
    }

    private async Task RefreshReviewAsync()
    {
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
        var data = new List<string>();
        if (CleanWorkingSets) data.Add("working sets");
        if (CleanOwn) data.Add("Purgia itself");
        if (CleanModified) data.Add("modified list");
        if (DeepFullStandby) data.Add("whole standby list");
        else if (CleanStandby) data.Add("standby list");
        if (DeepAllWorkingSets) data.Add("all working sets");
        if (DeepFileCache) data.Add("file cache");
        if (DeepCombine) data.Add("page combining");
        if (DeepRegistry) data.Add("registry cache");
        SelectionText = $"Selected: {sel.Count} {Plural(sel.Count, "process", "processes", "processes")}, about {ByteSize.Format(sel.Sum(r => r.WorkingSet))}   |   " +
                        "Data: " + (data.Count > 0 ? string.Join(", ", data) : "nothing");
    }

    private async Task ConfirmCleanAsync()
    {
        var o = new MemoryCleanOptions
        {
            WorkingSets = CleanWorkingSets, OwnMemory = CleanOwn, ModifiedList = CleanModified, StandbyList = CleanStandby,
            AllWorkingSets = DeepAllWorkingSets, FullStandbyList = DeepFullStandby, FileCache = DeepFileCache,
            CombinePages = DeepCombine, RegistryCache = DeepRegistry,
        };
        if (!o.Any) { Dialogs.Info("No data type is ticked."); return; }
        var selected = o.WorkingSets ? ReviewRows.Where(r => r.IsChecked).Select(r => r.Key).ToHashSet() : new HashSet<string>();
        if (o.WorkingSets && selected.Count == 0)
        {
            Dialogs.Info("No application is ticked. Tick applications or untick \"Application working sets\".");
            return;
        }

        await Task.Run(_engine.Scan);
        var checks = _engine.Preflight(o, selected);
        var text = new StringBuilder(SelectionText).Append("\n\nSafety checks:\n");
        foreach (var c in checks)
            text.Append(c.Level switch { PreflightLevel.Blocked => "[BLOCKED] ", PreflightLevel.Warning => "[WARNING] ", _ => "[OK] " }).Append(c.Text).Append('\n');
        if (checks.Any(c => c.Level == PreflightLevel.Blocked))
        {
            AppendLog("[SAFETY] Cleaning blocked by the safety checks.");
            Dialogs.Error(text.Append("\nCleaning is blocked by the safety checks above.").ToString(), "Cleaning blocked");
            return;
        }
        text.Append("\nNo files or application data are deleted. The selected processes only release memory from their working set.");
        if (o.Deep)
            text.Append("\n\nDeep cleaning: afterwards Windows and applications load their data and the file cache from disk again, so the PC can be slower for a minute or two.");
        text.Append("\n\nContinue to the final confirmation?");
        if (!Dialogs.Confirm(text.ToString(), "Confirm cleaning (1/2)"))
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
        ShowReport(r, before, after, gain);
        string msg = $"Done: {ByteSize.Format(r.FreedBytes + r.OwnFreed)} cleaned in {r.Trimmed} {Plural(r.Trimmed, "process", "processes", "processes")}, " +
                     $"free RAM {(gain >= 0 ? "+" : "-")}{ByteSize.Format(Math.Abs(gain))}.";
        StatusText = ReviewHint = msg;
        AppendLog(msg);
        LiveLog.Done("Memory: " + msg);
        Log.Write($"MEMORY clean: {r.Trimmed} processes, working sets {r.FreedBytes >> 20} MB, own {r.OwnFreed >> 20} MB, " +
                  $"modified list {r.ModifiedInfo}, standby list {r.StandbyInfo}" +
                  string.Concat(r.DeepResults.Select(d => $", {d.Name.ToLowerInvariant()} {d.Result}")) + $", free RAM {gain >> 20:+#;-#;0} MB");
        await RefreshReviewAsync();
        SelectedTab = 3;
    }

    // ------------------------------------------------------------ processes

    public ObservableCollection<MemoryProcRowVm> ProcessRows { get; } = new();
    public ICollectionView ProcessView { get; }

    public MemoryProcRowVm? SelectedProcess
    {
        get => _selectedProcess;
        set { if (SetProperty(ref _selectedProcess, value)) CommandManager.InvalidateRequerySuggested(); }
    }

    public ICommand TrimSelectedCommand { get; }
    public ICommand EndSelectedCommand { get; }

    private void RefreshProcesses() => ApplyProcesses(_engine.Snapshot());

    /// <summary>Updates the rows in place, so the selection and the scroll position stay</summary>
    private void ApplyProcesses(List<ProcSnapshot> snapshot)
    {
        var keys = new HashSet<string>(snapshot.Select(s => s.Key));
        foreach (var gone in _processIndex.Keys.Where(k => !keys.Contains(k)).ToList())
        {
            ProcessRows.Remove(_processIndex[gone]);
            _processIndex.Remove(gone);
        }
        foreach (var s in snapshot)
        {
            if (_processIndex.TryGetValue(s.Key, out var row)) row.Update(s);
            else
            {
                row = new MemoryProcRowVm(s);
                _processIndex[s.Key] = row;
                ProcessRows.Add(row);
            }
        }
        CommandManager.InvalidateRequerySuggested();
    }

    private async Task TrimSelectedAsync()
    {
        if (SelectedProcess is not { } p) return;
        if (p.IsProtected) { Dialogs.Info("This process is protected: " + p.Data.Reason); return; }
        if (!Dialogs.Confirm($"Trim the working set of {p.Name} (PID {p.Pid}, {ByteSize.Format(p.WorkingSet)})?\n\n" +
                             "Its data is preserved and Windows loads it back when the application needs it.", "Confirm trim"))
        {
            AppendLog("[SAFETY] Manual trim cancelled.");
            return;
        }
        long freed = await Task.Run(() => _engine.TrimOne(p.Key));
        AppendLog(freed < 0
            ? $"[MANUAL] {p.Name} (PID {p.Pid}): blocked (no access, quarantine, changed identity or critical memory pressure)"
            : $"[MANUAL] {p.Name} (PID {p.Pid}): {ByteSize.Format(freed)} freed");
        StatusText = freed < 0 ? $"{p.Name} could not be trimmed." : $"{p.Name}: {ByteSize.Format(freed)} freed.";
        await Task.Run(_engine.Scan);
        RefreshProcesses();
    }

    private async Task EndSelectedAsync()
    {
        if (SelectedProcess is not { } p) return;
        if (p.IsHard)
        {
            AppendLog($"[SAFETY] Ending blocked: {p.Name} ({p.Data.Reason})");
            Dialogs.Error($"Blocked: {p.Data.Reason}.\nEnding this process could crash Windows or cause a blue screen.", "Protected process");
            return;
        }
        if (!Dialogs.Confirm($"End {p.Name} (PID {p.Pid})?\n\nUnsaved data in this application will be lost.", "Confirm ending"))
            return;
        if (p.IsProtected && !Dialogs.Confirm($"{p.Name} is protected right now ({p.Data.Reason}).\nEnding an active application is risky.\n\nEnd it anyway?",
                "Second confirmation"))
            return;
        var error = await Task.Run(() => _engine.TryKill(p.Key));
        if (error is not null)
        {
            AppendLog("[KILL] " + error.Replace('\n', ' '));
            Dialogs.Error(error);
        }
        else
        {
            AppendLog($"[KILL] {p.Name} (PID {p.Pid}) ended");
            Log.Write($"MEMORY ended process {p.Name} (PID {p.Pid})");
            StatusText = $"{p.Name} ended.";
        }
        await Task.Run(_engine.Scan);
        RefreshProcesses();
    }

    // ------------------------------------------------------------ report and log

    public ObservableCollection<MemoryReportRowVm> ReportRows { get; } = new();
    public string ReportSummary { get => _reportSummary; private set => SetProperty(ref _reportSummary, value); }
    public string LogText => _log.ToString();
    public ICommand ClearLogCommand { get; }

    private void ShowReport(SweepResult r, MemoryStatus before, MemoryStatus after, long gain)
    {
        ReportRows.Clear();
        var items = r.Items.OrderByDescending(i => i.Freed).ToList();
        foreach (var i in items)
            ReportRows.Add(new MemoryReportRowVm(i.Name, i.Category, i.Pid.ToString(), i.Before, i.After, i.Freed, false));
        ReportRows.Add(new MemoryReportRowVm($"TOTAL ({items.Count} {Plural(items.Count, "process", "processes", "processes")})", "", "", null, null, r.FreedBytes, true));

        var o = r.Options;
        string Box(bool on) => on ? "[x]" : "[ ]";
        var sb = new StringBuilder();
        sb.AppendLine($"Cleaning of {r.Time:yyyy-MM-dd HH:mm:ss}");
        sb.AppendLine($"TOTAL CLEANED: {ByteSize.Format(r.FreedBytes + r.OwnFreed)}   (processes: {ByteSize.Format(r.FreedBytes)} in {r.Trimmed}, Purgia itself: {ByteSize.Format(r.OwnFreed)})");
        sb.AppendLine($"Free RAM: {Gb(before.AvailPhys)} GB -> {Gb(after.AvailPhys)} GB   ({(gain >= 0 ? "+" : "-")}{ByteSize.Format(Math.Abs(gain))})");
        sb.AppendLine();
        sb.AppendLine("Data:");
        sb.AppendLine($"  {Box(o.WorkingSets)} Application working sets: {(o.WorkingSets ? ByteSize.Format(r.FreedBytes) : "not selected")}");
        sb.AppendLine($"  {Box(o.OwnMemory)} Purgia itself (.NET GC): {(o.OwnMemory ? ByteSize.Format(r.OwnFreed) : "not selected")}");
        sb.AppendLine($"  {Box(o.ModifiedList)} Modified list: {r.ModifiedInfo}");
        sb.AppendLine($"  {Box(o.StandbyList || o.FullStandbyList)} Standby list ({(o.FullStandbyList ? "all priorities" : "low priority")}): {r.StandbyInfo}");
        foreach (var (name, result) in r.DeepResults) sb.AppendLine($"  [x] {name}: {result}");
        sb.AppendLine();
        sb.AppendLine("Cleaned processes: " + (items.Count > 0 ? string.Join(", ", items.Select(i => $"{i.Name} ({ByteSize.Format(i.Freed)})")) : "none"));
        sb.AppendLine();
        sb.Append($"Session total: {ByteSize.Format(_sessionFreed)} in {_sessionRuns} {Plural(_sessionRuns, "cleaning", "cleanings", "cleanings")}");
        ReportSummary = sb.ToString();
    }

    private void AppendLog(string line)
    {
        _log.Append(DateTime.Now.ToString("HH:mm:ss")).Append("  ").Append(line).Append(Environment.NewLine);
        if (_log.Length > MaxLogChars) _log.Remove(0, _log.Length - MaxLogChars / 2);
        OnPropertyChanged(nameof(LogText));
    }

    private void ClearLog()
    {
        if (!Dialogs.Confirm("Clear the operation log?\n\nThe report of the last cleaning stays.", "Clear log")) return;
        _log.Clear();
        AppendLog("[LOG] Log cleared.");
    }
}
