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

/// <summary>RAM / VRAM monitor with safe, confirmed memory cleaning (mark and sweep)</summary>
public sealed partial class MemoryViewModel : PageViewModel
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
}
