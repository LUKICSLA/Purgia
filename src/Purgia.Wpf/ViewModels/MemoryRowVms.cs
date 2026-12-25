using Purgia.Core.Memory;
using Purgia.Wpf.Mvvm;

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
