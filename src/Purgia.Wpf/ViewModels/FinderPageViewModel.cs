using System.Windows.Input;
using Purgia.Core.Analysis;
using Purgia.Core.Util;
using Purgia.Wpf.Mvvm;
using Purgia.Wpf.Services;

namespace Purgia.Wpf.ViewModels;

/// <summary>Row with a check box (file or folder)</summary>
public class CheckRowVm : ObservableObject
{
    private bool _isChecked;
    private readonly Action? _onChanged;

    public CheckRowVm(string path, bool isDirectory, long size, DateTime lastWriteUtc, Action? onChanged)
    {
        Path = path;
        IsDirectory = isDirectory;
        Size = size;
        LastWriteUtc = lastWriteUtc;
        _onChanged = onChanged;
    }

    public string Path { get; }
    public bool IsDirectory { get; }
    public long Size { get; }
    public DateTime LastWriteUtc { get; }
    public string Name => System.IO.Path.GetFileName(Path);
    public string Folder => System.IO.Path.GetDirectoryName(Path) ?? "";
    public string Extension => System.IO.Path.GetExtension(Path).TrimStart('.').ToUpperInvariant();

    public bool IsChecked
    {
        get => _isChecked;
        set { if (SetProperty(ref _isChecked, value)) _onChanged?.Invoke(); }
    }

    public void SetCheckedSilently(bool value)
    {
        _isChecked = value;
        OnPropertyChanged(nameof(IsChecked));
    }
}

/// <summary>Shared base for "find -> check -> delete" pages</summary>
public abstract class FinderPageViewModel<TRow> : PageViewModel where TRow : CheckRowVm
{
    private string _rootPath;
    private string _selectionText = "";
    protected readonly FinderProgress Progress = new();

    protected FinderPageViewModel(string defaultRoot)
    {
        _rootPath = defaultRoot;
        FindCommand = new AsyncCommand(FindAsync, () => IsIdle && !string.IsNullOrWhiteSpace(RootPath));
        BrowseCommand = new RelayCommand(() => { if (Dialogs.PickFolder(RootPath) is { } p) RootPath = p; }, () => IsIdle);
        DeleteCheckedCommand = new AsyncCommand(DeleteCheckedAsync, () => IsIdle && Rows.Any(r => r.IsChecked));
        CheckAllCommand = new RelayCommand(() => SetChecked(_ => true), () => IsIdle && Rows.Count > 0);
        CheckNoneCommand = new RelayCommand(() => SetChecked(_ => false), () => IsIdle && Rows.Count > 0);
        ShowInExplorerCommand = new RelayCommand(o => { if (o is CheckRowVm r) Dialogs.ShowInExplorer(r.Path); });
        ExportCsvCommand = new RelayCommand(ExportCsv, () => IsIdle && Rows.Count > 0);
    }

    public ICommand ExportCsvCommand { get; }

    protected virtual string[] CsvHeader => new[] { "Path", "Size (B)", "Size", "Modified" };

    protected virtual string[] CsvRow(TRow r) => new[]
    {
        r.Path, r.Size.ToString(), ByteSize.Format(r.Size),
        r.LastWriteUtc > DateTime.MinValue.AddDays(1) ? r.LastWriteUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm") : "",
    };

    private void ExportCsv()
    {
        var name = $"purgia_{Title.ToLowerInvariant().Replace(' ', '_')}_{DateTime.Now:yyyy-MM-dd_HHmm}.csv";
        if (Dialogs.SaveFile(name) is not { } file) return;
        try
        {
            Csv.Write(file, CsvHeader, Rows.Select(CsvRow));
            StatusText = $"Exported: {file}";
            LiveLog.Done($"Export CSV · {Rows.Count:N0} rows · {file}");
        }
        catch (Exception ex)
        {
            Dialogs.Error($"Export failed: {ex.Message}");
        }
    }

    public string RootPath { get => _rootPath; set => SetProperty(ref _rootPath, value); }
    public BulkCollection<TRow> Rows { get; } = new();
    public string SelectionText { get => _selectionText; private set => SetProperty(ref _selectionText, value); }

    public ICommand FindCommand { get; }
    public ICommand BrowseCommand { get; }
    public ICommand DeleteCheckedCommand { get; }
    public ICommand CheckAllCommand { get; }
    public ICommand CheckNoneCommand { get; }
    public ICommand ShowInExplorerCommand { get; }

    public string DeleteButtonText => App.Settings.UseRecycleBinForTools ? "Move selected to Recycle Bin" : "Permanently delete selected";

    public override void OnActivated() => OnPropertyChanged(nameof(DeleteButtonText));

    protected static IReadOnlyList<string> Exclusions
    {
        get
        {
            App.ReloadSettings(); // another window may have added one
            return App.Settings.Exclusions.ToList();
        }
    }

    protected void UpdateSelection()
    {
        var sel = Rows.Where(r => r.IsChecked).ToList();
        SelectionText = sel.Count == 0
            ? $"{Rows.Count:N0} items"
            : $"Selected: {sel.Count:N0} of {Rows.Count:N0} · {ByteSize.Format(sel.Sum(r => r.Size))}";
        CommandManager.InvalidateRequerySuggested();
    }

    protected void SetChecked(Func<TRow, bool> predicate)
    {
        foreach (var r in Rows) r.SetCheckedSilently(predicate(r));
        UpdateSelection();
    }

    protected abstract Task<List<TRow>> SearchAsync(string root, CancellationToken ct);
    protected virtual bool ValidateDeletion(List<TRow> rows) => true;
    protected virtual bool VerifyBeforeDelete(FileOps.Item item, CancellationToken ct) => true;
    protected virtual void AfterDelete(HashSet<string> deletedPaths) { }
    protected virtual double? ProgressFraction() =>
        Progress.Total > 0 && Progress.Processed > 0 ? (double)Progress.Processed / Progress.Total : null;

    private async Task FindAsync()
    {
        var root = RootPath.Trim();
        if (!Directory.Exists(root)) { Dialogs.Error($"Folder does not exist: {root}"); return; }

        Rows.Clear();
        UpdateSelection();
        Progress.Scanned = 0; Progress.Processed = 0; Progress.Total = 0;

        await RunBusyAsync("Searching…", async ct =>
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var rows = await SearchAsync(root, ct);
            Rows.ReplaceAll(rows);
            UpdateSelection();
            StatusText = $"Done: {rows.Count:N0} results, {Progress.Scanned:N0} items scanned in {sw.Elapsed.TotalSeconds:0.0} s.";
        },
        () => $"{Progress.Phase} · {Progress.Scanned:N0} · {Progress.CurrentPath}",
        ProgressFraction);
    }

    private async Task DeleteCheckedAsync()
    {
        var rows = Rows.Where(r => r.IsChecked).ToList();
        if (rows.Count == 0 || !ValidateDeletion(rows)) return;

        bool recycle = App.Settings.UseRecycleBinForTools;
        long bytes = rows.Sum(r => r.Size);
        var verb = recycle ? "Move to Recycle Bin" : "PERMANENTLY delete";
        if (!Dialogs.Confirm($"{verb} {rows.Count:N0} items ({ByteSize.Format(bytes)})?", "Confirm deletion")) return;

        App.ReloadSettings(); // another window may have added an exclusion
        FileOps.Outcome? outcome = null;
        await RunBusyAsync(recycle ? "Moving to Recycle Bin…" : "Deleting…", async ct =>
        {
            var items = rows.Select(r => new FileOps.Item(r.Path, r.IsDirectory, r.Size)).ToList();
            outcome = await Task.Run(() => FileOps.Delete(items, recycle, ct, VerifyBeforeDelete), ct);
            App.AddStats(outcome.BytesFreed, outcome.Deleted.Count);
            var deleted = outcome.Deleted.Select(d => d.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
            Rows.RemoveAll(rows.Where(r => deleted.Contains(r.Path)).ToHashSet());
            AfterDelete(deleted);
            UpdateSelection();
            StatusText = FileOps.Summarize(outcome, recycle).Split('\n')[0];
        });
        if (outcome is { Errors.Count: > 0 }) Dialogs.Info(FileOps.Summarize(outcome, recycle));
    }

    protected static string DefaultRoot() =>
        Path.GetPathRoot(Environment.GetFolderPath(Environment.SpecialFolder.Windows)) is { Length: > 0 } r ? r : "C:\\";
}
