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

public sealed class FileRowVm
{
    public required string Path { get; init; }
    public long Size { get; init; }
    public DateTime LastWriteUtc { get; init; }
}

public sealed class CategoryItemVm : ObservableObject
{
    private static readonly bool Elevated = Admin.IsElevated;
    private readonly Action<CategoryItemVm> _onCheckedChanged;
    private bool _isChecked;
    private long? _size;
    private long _count;
    private string _status = "";
    private CategoryScanResult? _scan;
    private bool _isSelected;

    public CategoryItemVm(CleanCategory category, bool isChecked, Action<CategoryItemVm> onCheckedChanged,
        Action<CategoryItemVm> onSelect)
    {
        Category = category;
        _isChecked = isChecked;
        _onCheckedChanged = onCheckedChanged;
        SelectCommand = new RelayCommand(() => onSelect(this));
    }

    public ICommand SelectCommand { get; }
    public bool IsSelected { get => _isSelected; set => SetProperty(ref _isSelected, value); }

    public CleanCategory Category { get; }
    public string Name => Category.Name;
    public string Description => Category.Description;
    public string? Warning => Category.Warning;
    public bool AdminMissing => Category.RequiresAdmin && !Elevated;

    public bool IsChecked
    {
        get => _isChecked;
        set
        {
            if (SetProperty(ref _isChecked, value)) _onCheckedChanged(this);
        }
    }

    public CategoryScanResult? Scan
    {
        get => _scan;
        set
        {
            _scan = value;
            _size = value?.TotalBytes;
            _count = value?.FileCount ?? 0;
            OnPropertyChanged();
            OnPropertyChanged(nameof(SizeText));
            OnPropertyChanged(nameof(SizeValue));
            OnPropertyChanged(nameof(RunningText));
            OnPropertyChanged(nameof(TopFiles));
            OnPropertyChanged(nameof(CountText));
        }
    }

    public long SizeValue => _size ?? 0;
    public string SizeText => _size is null ? "" : ByteSize.Format(_size.Value);
    public string CountText => _size is null ? "" : $"{_count:N0} {(Category.Kind == CategoryKind.RecycleBin ? "items" : "files")}";

    public string Status { get => _status; set => SetProperty(ref _status, value); }

    private string? _historyText;
    /// <summary>"Came back within 3 days…" – learned from earlier cleanups</summary>
    public string? HistoryText { get => _historyText; set => SetProperty(ref _historyText, value); }

    public string? RunningText => Scan is { RunningProcesses.Count: > 0 } s
        ? "Running: " + string.Join(", ", s.RunningProcesses) + " – locked files will be skipped"
        : null;

    public IEnumerable<string> Targets => Category.Kind switch
    {
        CategoryKind.RecycleBin => new[] { "Recycle Bin on all drives" },
        CategoryKind.Discovered => Category.Roots.Select(r => r + " (whole drive, system folders skipped)"),
        _ => Category.Targets.Where(t => Directory.Exists(t.Directory)).Select(t => t.ToString()),
    };

    /// <summary>Largest files found (for preview)</summary>
    public IEnumerable<FileRowVm> TopFiles => Scan is null
        ? Enumerable.Empty<FileRowVm>()
        : Scan.Files.OrderByDescending(f => f.Length).Take(500)
            .Select(f => new FileRowVm { Path = f.Path, Size = f.Length, LastWriteUtc = f.LastWriteUtc }).ToList();
}

public sealed class CategoryGroupVm : ObservableObject
{
    private bool _updating;

    private readonly Action<IEnumerable<CategoryItemVm>, bool> _manyChecked;

    /// <param name="manyChecked">Ticks many categories and saves the choice once</param>
    public CategoryGroupVm(string name, Action<IEnumerable<CategoryItemVm>, bool> manyChecked)
    {
        Name = name;
        _manyChecked = manyChecked;
    }

    public string Name { get; }
    public ObservableCollection<CategoryItemVm> Items { get; } = new();

    public bool? IsAllChecked
    {
        get
        {
            if (Items.All(i => i.IsChecked)) return true;
            if (Items.All(i => !i.IsChecked)) return false;
            return null;
        }
        set
        {
            _updating = true;
            _manyChecked(Items, value == true);
            _updating = false;
            OnPropertyChanged();
            OnPropertyChanged(nameof(SizeText));
        }
    }

    public string SizeText
    {
        get
        {
            var scanned = Items.Where(i => i.Scan is not null && i.IsChecked).ToList();
            return scanned.Count == 0 ? "" : ByteSize.Format(scanned.Sum(i => i.SizeValue));
        }
    }

    public void Refresh()
    {
        if (_updating) return;
        OnPropertyChanged(nameof(IsAllChecked));
        OnPropertyChanged(nameof(SizeText));
    }
}

public sealed class CleanerViewModel : PageViewModel
{
    private volatile string _livePath = "";
    private double _liveProgress = double.NaN;
    private CategoryItemVm? _selected;
    private string _summary = "Select categories and click Analyze. Nothing is deleted without confirmation.";
    private bool _loaded;

    public CleanerViewModel()
    {
        App.CustomRulesChanged += OnCustomRulesChanged;
        AnalyzeCommand = new AsyncCommand(AnalyzeAsync, () => IsIdle && AnyChecked);
        DeepScanCommand = new AsyncCommand(DeepScanAsync, () => IsIdle);
        CleanCommand = new AsyncCommand(CleanAsync, () => IsIdle && AnyChecked);
        SelectRecommendedCommand = new RelayCommand(() => SetAll(i => i.Category.DefaultEnabled), () => IsIdle);
        SelectAllCommand = new RelayCommand(() => SetAll(_ => true), () => IsIdle);
        SelectNoneCommand = new RelayCommand(() => SetAll(_ => false), () => IsIdle);
        ReloadCommand = new RelayCommand(Load, () => IsIdle);
    }

    public override string Title => "Cleanup";
    public override string Glyph => "";

    public ObservableCollection<CategoryGroupVm> Groups { get; } = new();

    public CategoryItemVm? SelectedItem
    {
        get => _selected;
        set
        {
            if (_selected is not null) _selected.IsSelected = false;
            if (SetProperty(ref _selected, value) && value is not null) value.IsSelected = true;
            else if (value is not null) value.IsSelected = true;
        }
    }

    public string Summary { get => _summary; private set => SetProperty(ref _summary, value); }

    public ICommand AnalyzeCommand { get; }
    public ICommand DeepScanCommand { get; }
    public ICommand CleanCommand { get; }
    public ICommand SelectRecommendedCommand { get; }
    public ICommand SelectAllCommand { get; }
    public ICommand SelectNoneCommand { get; }
    public ICommand ReloadCommand { get; }

    private IEnumerable<CategoryItemVm> AllItems => Groups.SelectMany(g => g.Items);
    private bool AnyChecked => AllItems.Any(i => i.IsChecked);

    public override void OnActivated()
    {
        if (!_loaded) Load();
    }

    private void OnCustomRulesChanged()
    {
        if (!_loaded) return;
        if (IsBusy) { _loaded = false; return; } // reloaded the next time the page is shown
        Load();
    }

    private void Load()
    {
        _loaded = true;
        Groups.Clear();
        var selection = App.Settings.CategorySelection;
        foreach (var grp in CategoryCatalog.Build(App.Settings.CustomRules).GroupBy(c => c.Group).OrderBy(g => g.Key))
        {
            var gvm = new CategoryGroupVm(CleanCategory.GroupName(grp.Key), (items, on) => CheckMany(items, _ => on));
            foreach (var c in grp)
            {
                bool isChecked = selection.TryGetValue(c.Id, out var s) ? s : c.DefaultEnabled;
                gvm.Items.Add(new CategoryItemVm(c, isChecked, OnItemChecked, i => SelectedItem = i));
            }
            Groups.Add(gvm);
        }
        ShowHistory(AdvisorStore.Load());
        SelectedItem = Groups.FirstOrDefault()?.Items.FirstOrDefault();
        UpdateSummaryFromScans();
    }

    /// <summary>Marks categories that filled up again soon after the last cleanup</summary>
    private void ShowHistory(AdvisorMemory memory)
    {
        var now = DateTime.UtcNow;
        foreach (var i in AllItems)
            i.HistoryText = App.Settings.AdvisorLearn && memory.CameBackIn(i.Category.Id, now) is { } days
                ? $"Came back within {(days <= 1 ? "a day" : $"{Math.Ceiling(days):0} days")} last time – cleaning it has little effect" : null;
    }

    private void OnItemChecked(CategoryItemVm item)
    {
        App.Settings.CategorySelection[item.Category.Id] = item.IsChecked;
        if (_checkingMany) return;
        App.SaveSettings();
        Groups.FirstOrDefault(g => g.Items.Contains(item))?.Refresh();
        UpdateSummaryFromScans();
    }

    private void SetAll(Func<CategoryItemVm, bool> predicate) => CheckMany(AllItems, predicate);

    private bool _checkingMany;

    /// <summary>Saves the settings and adds up the sizes once, not after every category</summary>
    private void CheckMany(IEnumerable<CategoryItemVm> items, Func<CategoryItemVm, bool> predicate)
    {
        _checkingMany = true;
        try { foreach (var i in items.ToList()) i.IsChecked = predicate(i); }
        finally { _checkingMany = false; }
        App.SaveSettings();
        RefreshGroups();
        UpdateSummaryFromScans();
    }

    private static CleanOptions Options()
    {
        App.ReloadSettings(); // another window may have added an exclusion
        return new() { TempMinAgeHours = App.Settings.TempMinAgeHours, Exclusions = App.Settings.Exclusions.ToList() };
    }

    private void UpdateSummaryFromScans()
    {
        var scanned = AllItems.Where(i => i.IsChecked && i.Scan is not null).ToList();
        if (scanned.Count == 0) return;
        long bytes = scanned.Sum(i => i.SizeValue);
        long files = scanned.Sum(i => i.Scan!.FileCount);
        Summary = $"To clean: {ByteSize.Format(bytes)} ({files:N0} {Plural(files, "file", "files", "files")}) in {scanned.Count} {Plural(scanned.Count, "category", "categories", "categories")}.";
    }

    private async Task AnalyzeAsync()
    {
        var items = AllItems.Where(i => i.IsChecked).ToList();
        var opt = Options();
        await RunBusyAsync("Analyzing…", async ct =>
        {
            int done = 0;
            foreach (var item in items)
            {
                ct.ThrowIfCancellationRequested();
                item.Status = "Analyzing…";
                try { item.Scan = await Task.Run(() => CleanEngine.Scan(item.Category, opt, ct, d => _livePath = d), ct); }
                finally { item.Status = ""; } // also when it was cancelled
                _liveProgress = (double)++done / items.Count;
                RefreshGroups();
            }
            UpdateSummaryFromScans();
            var sizes = items.Where(i => i.Category.Kind == CategoryKind.Files && i.Scan is not null)
                .Select(i => (i.Category.Id, i.Scan!.TotalBytes)).ToList();
            ShowHistory(await Task.Run(() => AdvisorStore.Observe(sizes)));
            StatusText = "Analysis finished.";
        }, () => _livePath, () => _liveProgress, showTimeLeft: false);
        _liveProgress = double.NaN;
    }

    private async Task CleanAsync()
    {
        var items = AllItems.Where(i => i.IsChecked).ToList();

        // 1) fill in missing analyses
        if (items.Any(i => i.Scan is null))
        {
            await AnalyzeAsync();
            if (items.Any(i => i.Scan is null)) return; // cancelled
        }

        long bytes = items.Sum(i => i.SizeValue);
        long files = items.Sum(i => i.Scan!.FileCount);
        if (bytes == 0 && files == 0)
        {
            Dialogs.Info("There is nothing to clean in the selected categories.");
            return;
        }

        var running = items.SelectMany(i => i.Scan!.RunningProcesses).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (running.Count > 0 &&
            Dialogs.Confirm($"These applications are running: {string.Join(", ", running)}.\n\nTheir open files cannot be deleted. Close them now?\n\nPurgia asks them to close like clicking X - nothing is killed and the apps can still ask you to save your work.",
                "Close running applications"))
        {
            bool closed = false;
            await RunBusyAsync("Closing applications…", async ct =>
            {
                running = await Task.Run(() => AppCloser.CloseGracefully(running, TimeSpan.FromSeconds(10), ct), ct);
                StatusText = running.Count == 0 ? "Applications closed." : "Still running: " + string.Join(", ", running);
                closed = true;
            });
            if (!closed) return; // cancelled
        }

        if (App.Settings.ConfirmBeforeDelete)
        {
            var msg = $"Permanently delete {files:N0} {Plural(files, "file", "files", "files")} ({ByteSize.Format(bytes)}) from {items.Count} categories?";
            if (running.Count > 0)
                msg += $"\n\nThese applications are running: {string.Join(", ", running)}.\nTheir open files will be skipped – close them for a full cleanup.";
            if (!Dialogs.Confirm(msg, "Confirm cleanup")) return;
        }

        var opt = Options();
        var total = new DeleteResult();
        bool finished = false;
        long filesDone = 0;
        DeleteResult? current = null;
        await RunBusyAsync("Cleaning…", async ct =>
        {
            foreach (var item in items)
            {
                ct.ThrowIfCancellationRequested();
                if (item.Scan is not { } scan) continue;
                item.Status = "Cleaning…";
                var r = current = new DeleteResult();
                try { await Task.Run(() => CleanEngine.Clean(scan, opt, ct, f => _livePath = f, r), ct); }
                finally
                {
                    // also when it was cancelled halfway: the files are gone and the old size is no longer true
                    total.Merge(r);
                    item.Status = r.FilesFailed > 0
                        ? $"Freed {ByteSize.Format(r.BytesFreed)} · {r.FilesFailed:N0} skipped (in use)"
                        : $"Freed {ByteSize.Format(r.BytesFreed)}";
                    item.Scan = null;
                }
                current = new DeleteResult();
                filesDone += scan.FileCount;
                RefreshGroups();
            }
            finished = true;
            string lockers = "";
            if (total.LockedPaths.Count > 0)
            {
                var apps = await Task.Run(() => FileLocks.WhoLocks(total.LockedPaths), ct);
                if (apps.Count > 0) lockers = " Held open by: " + FileLocks.Describe(apps) + ".";
            }
            Summary = $"Done – freed {ByteSize.Format(total.BytesFreed)} ({total.FilesDeleted:N0} files)." +
                      (total.FilesFailed > 0 ? $" {total.FilesFailed:N0} files are in use and were skipped." + lockers : "");
            StatusText = "Cleanup finished.";
        }, () => _livePath, () => files > 0 && current is { } c ? Math.Min(1, (double)(filesDone + c.FilesDeleted + c.FilesFailed) / files) : null);
        App.AddStats(total.BytesFreed, total.NewlyDeleted);
        if (!finished)
        {
            RefreshGroups();
            Summary = $"Stopped – {ByteSize.Format(total.BytesFreed)} ({total.FilesDeleted:N0} files) were freed until then.";
        }
        _liveProgress = double.NaN;
    }

    /// <summary>Searches the whole PC for junk the catalog does not know (app caches anywhere, forgotten temp files…)</summary>
    private async Task DeepScanAsync()
    {
        var opt = Options();
        var known = CategoryCatalog.Build(App.Settings.CustomRules);
        var deepOpt = new DeepScanOptions { Exclusions = opt.Exclusions };
        List<CategoryScanResult>? found = null;

        await RunBusyAsync("Deep scan – searching the whole PC…", async ct =>
        {
            found = await Task.Run(() => DeepScan.Run(known, deepOpt, ct, d => _livePath = d), ct);
        }, () => _livePath);
        if (found is null) return; // cancelled or failed

        var name = CleanCategory.GroupName(CleanGroup.Deep);
        var old = Groups.FirstOrDefault(g => g.Name == name);
        if (old is not null) Groups.Remove(old);

        if (found.Count == 0)
        {
            Summary = "Deep scan finished – nothing extra found outside the regular categories.";
            StatusText = "Deep scan finished.";
            return;
        }

        var selection = App.Settings.CategorySelection;
        var group = new CategoryGroupVm(name, (items, on) => CheckMany(items, _ => on));
        foreach (var r in found)
        {
            bool isChecked = selection.TryGetValue(r.Category.Id, out var s) ? s : r.Category.DefaultEnabled;
            group.Items.Add(new CategoryItemVm(r.Category, isChecked, OnItemChecked, i => SelectedItem = i) { Scan = r });
        }
        Groups.Insert(0, group);
        group.Refresh();
        SelectedItem = group.Items[0];

        long bytes = found.Sum(r => r.TotalBytes);
        StatusText = "Deep scan finished.";
        Summary = $"Deep scan found {ByteSize.Format(bytes)} in {found.Count} {Plural(found.Count, "place", "places", "places")} the regular cleanup does not cover – review them at the top of the list.";
    }

    private void RefreshGroups()
    {
        foreach (var g in Groups) g.Refresh();
    }
}
