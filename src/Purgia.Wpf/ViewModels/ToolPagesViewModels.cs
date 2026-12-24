using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows.Data;
using System.Windows.Input;
using Purgia.Core.Analysis;
using Purgia.Core.IO;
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
            var sb = new System.Text.StringBuilder();
            sb.AppendLine(string.Join(';', CsvHeader.Select(Csv)));
            foreach (var r in Rows) sb.AppendLine(string.Join(';', CsvRow(r).Select(Csv)));
            File.WriteAllText(file, sb.ToString(), new System.Text.UTF8Encoding(true)); // BOM for Excel
            StatusText = $"Exported: {file}";
            LiveLog.Done($"Export CSV · {Rows.Count:N0} rows · {file}");
        }
        catch (Exception ex)
        {
            Dialogs.Error($"Export failed: {ex.Message}");
        }

        static string Csv(string s) =>
            s.IndexOfAny(new[] { ';', '"', '\n', '\r' }) >= 0 ? "\"" + s.Replace("\"", "\"\"") + "\"" : s;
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

// ======================================================================== Large files

public sealed class LargeFilesViewModel : FinderPageViewModel<CheckRowVm>
{
    private int _minSizeMb = 100;
    private int _topN = 500;

    public LargeFilesViewModel() : base(DefaultRoot())
    {
        ShredCommand = new AsyncCommand(ShredAsync, () => IsIdle && Rows.Any(r => r.IsChecked));
    }

    public ICommand ShredCommand { get; }

    /// <summary>Overwrites and deletes the selected files</summary>
    private async Task ShredAsync()
    {
        var rows = Rows.Where(r => r.IsChecked).ToList();
        bool ssd = rows.Count > 0 && Purgia.Core.Defrag.Defragmenter.IsSsd(rows[0].Path[..2]) == true;
        if (!Dialogs.Confirm($"Securely delete {rows.Count:N0} files ({ByteSize.Format(rows.Sum(r => r.Size))})?\n\n" +
                             "The content is overwritten with random data and the files are deleted permanently – they cannot be restored from the Recycle Bin or with recovery tools." +
                             (ssd ? "\n\nNote: overwriting is not guaranteed on SSDs (the controller writes elsewhere). Drive encryption (BitLocker) is more reliable." : ""),
                "Secure delete"))
            return;

        int ok = 0;
        var errors = new List<string>();
        long freed = 0, bytes = rows.Sum(r => r.Size), processed = 0;
        var exclusions = new PathFilter(Exclusions);
        await RunBusyAsync("Securely deleting…", async ct =>
        {
            LiveLog.Section($"Secure deletion of {rows.Count} files");
            foreach (var r in rows)
            {
                ct.ThrowIfCancellationRequested();
                if (exclusions.WhyKept(r.Path, false) is { } kept)
                {
                    errors.Add($"{r.Path} ({kept})");
                    processed += r.Size;
                    continue;
                }
                bool done = await Task.Run(() => Purgia.Core.IO.SecureDelete.OverwriteAndDelete(r.Path, 1, ct, out var err) || Fail(err), ct);
                if (done) { ok++; freed += r.Size; Rows.Remove(r); LiveLog.Add(LiveKind.Delete, "Overwritten and deleted · " + r.Path); }
                else errors.Add(r.Path);
                processed += r.Size;
            }
            StatusText = $"Securely deleted: {ok}" + (errors.Count > 0 ? $", failed: {errors.Count}" : "");
        }, progressProbe: () => bytes > 0 ? (double)processed / bytes : null);
        App.AddStats(freed, ok); // also what was deleted before a cancel
        UpdateSelection();
        if (errors.Count > 0) Dialogs.Info("Could not delete (file in use, protected or excluded):\n\n" + string.Join("\n", errors.Take(10)));

        static bool Fail(string? err) { if (err is not null) LiveLog.Warn(err); return false; }
    }

    public override string Title => "Large files";
    public override string Glyph => "\uE721";

    public int MinSizeMb { get => _minSizeMb; set => SetProperty(ref _minSizeMb, Math.Max(1, value)); }
    public int TopN { get => _topN; set => SetProperty(ref _topN, Math.Clamp(value, 10, 100_000)); }

    protected override Task<List<CheckRowVm>> SearchAsync(string root, CancellationToken ct)
    {
        long min = MinSizeMb * 1024L * 1024L;
        int top = TopN;
        var excl = Exclusions;
        return Task.Run(() => LargeFileFinder.Find(root, min, top, excl, Progress, ct)
            .Select(f => new CheckRowVm(f.Path, false, f.Length, f.LastWriteUtc, UpdateSelection))
            .ToList(), ct);
    }

    protected override double? ProgressFraction() => null;
}

// ======================================================================== Empty folders

public sealed class EmptyFoldersViewModel : FinderPageViewModel<CheckRowVm>
{
    public EmptyFoldersViewModel() : base(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)) { }

    public override string Title => "Empty folders";
    public override string Glyph => "\uE8B7";

    protected override Task<List<CheckRowVm>> SearchAsync(string root, CancellationToken ct)
    {
        bool junk = App.Settings.EmptyFoldersIgnoreJunkFiles;
        var excl = Exclusions;
        return Task.Run(() => EmptyFolderFinder.Find(root, junk, excl, Progress, ct)
            .Select(p =>
            {
                DateTime lw = DateTime.MinValue;
                try { lw = Directory.GetLastWriteTimeUtc(p); } catch { }
                var row = new CheckRowVm(p, true, 0, lw, UpdateSelection);
                row.SetCheckedSilently(true);
                return row;
            })
            .ToList(), ct);
    }

    protected override bool VerifyBeforeDelete(FileOps.Item item, CancellationToken ct) =>
        EmptyFolderFinder.IsStillEmpty(item.Path, App.Settings.EmptyFoldersIgnoreJunkFiles);

    protected override double? ProgressFraction() => null;
}

// ======================================================================== Project artifacts

public sealed class ArtifactRowVm : CheckRowVm
{
    public ArtifactRowVm(ArtifactItem a, Action onChanged) : base(a.Path, true, a.Bytes, a.NewestUtc, onChanged)
    {
        Kind = a.Kind;
        Project = a.ProjectDir;
        Files = a.Files;
    }

    public string Kind { get; }
    public string Project { get; }
    public string ProjectName => System.IO.Path.GetFileName(Project);
    public long Files { get; }
    public string AgeText
    {
        get
        {
            if (LastWriteUtc == DateTime.MinValue) return "";
            var days = (int)(DateTime.UtcNow - LastWriteUtc).TotalDays;
            return days switch { 0 => "today", 1 => "yesterday", < 60 => $"{days} days ago", _ => $"{days / 30} months ago" };
        }
    }
    public int AgeDays => LastWriteUtc == DateTime.MinValue ? 0 : (int)(DateTime.UtcNow - LastWriteUtc).TotalDays;
}

public sealed class ProjectsViewModel : FinderPageViewModel<ArtifactRowVm>
{
    private int _olderThanDays = 30;

    public ProjectsViewModel() : base(GuessProjectsRoot())
    {
        CheckOldCommand = new RelayCommand(() => SetChecked(r => r.AgeDays >= OlderThanDays), () => IsIdle && Rows.Count > 0);
    }

    public override string Title => "Projects";

    protected override string[] CsvHeader => new[] { "Project", "Type", "Path", "Size (B)", "Size", "Files", "Last modified" };
    protected override string[] CsvRow(ArtifactRowVm r) => new[]
    {
        r.Project, r.Kind, r.Path, r.Size.ToString(), ByteSize.Format(r.Size), r.Files.ToString(),
        r.LastWriteUtc > DateTime.MinValue.AddDays(1) ? r.LastWriteUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm") : "",
    };
    public override string Glyph => "\uE943";

    public int OlderThanDays { get => _olderThanDays; set => SetProperty(ref _olderThanDays, Math.Max(0, value)); }
    public ICommand CheckOldCommand { get; }

    protected override Task<List<ArtifactRowVm>> SearchAsync(string root, CancellationToken ct)
    {
        var excl = Exclusions;
        return Task.Run(() => ProjectArtifactFinder.Find(root, excl, Progress, ct)
            .Select(a => new ArtifactRowVm(a, UpdateSelection)).ToList(), ct);
    }

    private static string GuessProjectsRoot()
    {
        return ProjectArtifactFinder.DefaultRoots().FirstOrDefault() ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    }
}

// ======================================================================== Duplicates

public sealed class DupGroupVm : ObservableObject
{
    private int _count;
    public required long Size { get; init; }
    /// <summary>Copies that are left</summary>
    public required int Count { get => _count; set { if (SetProperty(ref _count, value)) OnPropertyChanged(nameof(Header)); } }
    /// <summary>Custom header (similar photos)</summary>
    public string? Label { get; init; }
    public string Header => Label ?? $"{Count} copies · {ByteSize.Format(Size)} each · {ByteSize.Format(Size * (Count - 1))} wasted";
    public override string ToString() => Header;
}

public sealed class DupRowVm : CheckRowVm
{
    public DupRowVm(FsEntry f, DupGroupVm group, Action onChanged) : base(f.Path, false, f.Length, f.LastWriteUtc, onChanged)
        => Group = group;

    public DupGroupVm Group { get; }
}

public sealed class DuplicatesViewModel : FinderPageViewModel<DupRowVm>
{
    private int _minSizeKb = 1024;

    public DuplicatesViewModel() : base(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile))
    {
        View = CollectionViewSource.GetDefaultView(Rows);
        View.GroupDescriptions.Add(new PropertyGroupDescription(nameof(DupRowVm.Group)));
        KeepOldestCommand = new RelayCommand(() => AutoSelect(keepNewest: false), () => IsIdle && Rows.Count > 0);
        KeepNewestCommand = new RelayCommand(() => AutoSelect(keepNewest: true), () => IsIdle && Rows.Count > 0);
        KeepLargestCommand = new RelayCommand(KeepLargest, () => IsIdle && Rows.Count > 0);
        LinkCheckedCommand = new AsyncCommand(LinkCheckedAsync, () => IsIdle && !IsSimilarMode && Rows.Any(r => r.IsChecked));
    }

    public ICommand LinkCheckedCommand { get; }

    /// <summary>Checked copies become hard links to the unchecked copy of their group - space is freed, every path keeps working</summary>
    private async Task LinkCheckedAsync()
    {
        var rows = Rows.Where(r => r.IsChecked).ToList();
        if (rows.Count == 0 || !ValidateDeletion(rows)) return;
        long bytes = rows.Sum(r => r.Size);
        if (!Dialogs.Confirm($"Replace {rows.Count:N0} checked copies ({ByteSize.Format(bytes)}) with hard links to the unchecked copy in each group?\n\n" +
                             "Every file stays where it is and opens normally, but the data is stored only once, so the space is freed.\n\n" +
                             "Linked copies share their content: editing one changes all of them. Best for photos, music, videos, installers and game files – not for documents you edit. Works on NTFS drives within one drive.",
                "Replace with hard links"))
            return;

        int ok = 0;
        long freed = 0;
        var errors = new List<string>();
        await RunBusyAsync("Creating hard links…", async ct =>
        {
            foreach (var g in rows.GroupBy(r => r.Group))
            {
                var keep = Rows.First(r => r.Group == g.Key && !r.IsChecked);
                foreach (var r in g)
                {
                    ct.ThrowIfCancellationRequested();
                    try
                    {
                        freed += await Task.Run(() => HardLinks.ReplaceWithLink(keep.Path, r.Path, ct), ct);
                        ok++;
                        Rows.Remove(r);
                        LiveLog.Add(LiveKind.Delete, $"Hard link · {r.Path} → {keep.Path}");
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        errors.Add($"{System.IO.Path.GetFileName(r.Path)}: {ex.Message}");
                    }
                }
            }
            AfterDelete(new HashSet<string>());
            App.AddStats(freed, 0);
            UpdateSelection();
            StatusText = $"Linked {ok:N0} copies, freed {ByteSize.Format(freed)}" + (errors.Count > 0 ? $", failed {errors.Count}" : "");
        });
        if (errors.Count > 0)
            Dialogs.Info($"Linked {ok:N0} of {rows.Count:N0} copies.\n\nFailed:\n" + string.Join("\n", errors.Take(8)) + (errors.Count > 8 ? $"\n… and {errors.Count - 8} more" : ""));
    }

    public override string Title => "Duplicates";

    public static readonly string[] Modes = { "Identical files (SHA-256)", "Similar photos" };
    public static readonly string[] Similarities = { "Same photo (strict)", "Same photo, edited or resized", "Similar shots (loose)" };
    private string _mode = Modes[0];
    private string _similarity = Similarities[1];
    public IEnumerable<string> ModeOptions => Modes;
    public IEnumerable<string> SimilarityOptions => Similarities;
    public string Mode
    {
        get => _mode;
        set
        {
            if (!SetProperty(ref _mode, value)) return;
            OnPropertyChanged(nameof(IsSimilarMode));
            OnPropertyChanged(nameof(ModeDescription));
            MinSizeKb = IsSimilarMode ? 30 : 1024;
            OnPropertyChanged(nameof(MinSizeKb));
            Rows.Clear();
            UpdateSelection();
        }
    }
    public string ModeDescription => IsSimilarMode
        ? "Photos that look the same even though the files differ – resized copies, re-saved or slightly edited versions and burst shots. Compared by a perceptual fingerprint of the picture, not by the bytes."
        : "Files with identical content – size, start and end of the file and finally the whole content (SHA-256) are compared. The name does not matter.";
    public string Similarity { get => _similarity; set => SetProperty(ref _similarity, value); }
    public bool IsSimilarMode => _mode == Modes[1];
    public ICommand KeepLargestCommand { get; }

    /// <summary>Keeps the largest file per group</summary>
    private void KeepLargest()
    {
        foreach (var g in Rows.GroupBy(r => r.Group))
        {
            var keep = g.MaxBy(r => r.Size);
            foreach (var r in g) r.SetCheckedSilently(r != keep);
        }
        UpdateSelection();
    }

    protected override string[] CsvHeader => new[] { "Group", "Path", "Size (B)", "Size", "Modified", "Marked for deletion" };
    protected override string[] CsvRow(DupRowVm r) => new[]
    {
        r.Group.Header, r.Path, r.Size.ToString(), ByteSize.Format(r.Size),
        r.LastWriteUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm"), r.IsChecked ? "yes" : "no",
    };
    public override string Glyph => "\uE8C8";

    public ICollectionView View { get; }
    public int MinSizeKb { get => _minSizeKb; set => SetProperty(ref _minSizeKb, Math.Max(1, value)); }
    public ICommand KeepOldestCommand { get; }
    public ICommand KeepNewestCommand { get; }

    protected override Task<List<DupRowVm>> SearchAsync(string root, CancellationToken ct)
    {
        long min = MinSizeKb * 1024L;
        var excl = Exclusions;
        if (IsSimilarMode)
        {
            int distance = Array.IndexOf(Similarities, _similarity) switch { 0 => 2, 2 => 7, _ => 5 };
            return Task.Run(() =>
            {
                var list = new List<DupRowVm>();
                foreach (var g in SimilarImageFinder.Find(root, min, excl, ImageHasher.Hash, distance, Progress, ct))
                {
                    long total = g.Files.Sum(f => f.Length), best = g.Files.Max(f => f.Length);
                    var gvm = new DupGroupVm
                    {
                        Size = best, Count = g.Files.Count,
                        Label = $"{g.Files.Count} similar photos · {ByteSize.Format(total - best)} could be freed" +
                                (g.MaxDistance == 0 ? " · practically identical" : $" · difference {g.MaxDistance}/64"),
                    };
                    foreach (var f in g.Files.OrderByDescending(f => f.Length))
                        list.Add(new DupRowVm(f, gvm, UpdateSelection));
                }
                return list;
            }, ct);
        }
        return Task.Run(() =>
        {
            var list = new List<DupRowVm>();
            foreach (var g in DuplicateFinder.Find(root, min, excl, Progress, ct))
            {
                var gvm = new DupGroupVm { Size = g.Size, Count = g.Files.Count };
                foreach (var f in g.Files.OrderBy(f => f.LastWriteUtc))
                    list.Add(new DupRowVm(f, gvm, UpdateSelection));
            }
            return list;
        }, ct);
    }

    /// <summary>Keeps one file per group, checks the rest</summary>
    private void AutoSelect(bool keepNewest)
    {
        foreach (var g in Rows.GroupBy(r => r.Group))
        {
            var keep = keepNewest ? g.MaxBy(r => r.LastWriteUtc) : g.MinBy(r => r.LastWriteUtc);
            foreach (var r in g) r.SetCheckedSilently(r != keep);
        }
        UpdateSelection();
    }

    private Dictionary<string, List<DupRowVm>> _kept = new();

    /// <summary>The search may be hours old: without a copy that is really there the last one would be deleted</summary>
    protected override bool VerifyBeforeDelete(FileOps.Item item, CancellationToken ct)
    {
        if (!_kept.TryGetValue(item.Path, out var kept)) return false;
        if (!IsSimilarMode) return HardLinks.HasOtherCopy(item.Path, kept.Select(k => k.Path), ct);
        return kept.Any(k => // similar photos differ in bytes, so it has to be the file that was compared
        {
            var f = new FileInfo(k.Path);
            return f.Exists && f.Length == k.Size && f.LastWriteTimeUtc == k.LastWriteUtc && !HardLinks.IsSamePlace(item.Path, k.Path);
        });
    }

    /// <summary>Safety net: no group may have all copies checked</summary>
    protected override bool ValidateDeletion(List<DupRowVm> rows)
    {
        _kept = Rows.GroupBy(r => r.Group).SelectMany(g => g.Where(r => r.IsChecked).Select(r => (r.Path, Kept: g.Where(k => !k.IsChecked).ToList())))
            .GroupBy(r => r.Path).ToDictionary(g => g.Key, g => g.First().Kept);
        var full = Rows.GroupBy(r => r.Group).Where(g => g.All(r => r.IsChecked)).ToList();
        if (full.Count == 0) return true;
        Dialogs.Error($"In {full.Count} {Plural(full.Count, "group", "groups", "groups")} all copies are checked. " +
                      "Keep at least one copy in each group (e.g. with the “Keep oldest” button).");
        return false;
    }

    protected override void AfterDelete(HashSet<string> deletedPaths)
    {
        // groups with a single remaining file are no longer duplicates
        var groups = Rows.GroupBy(r => r.Group).Select(g => (Group: g.Key, Rows: g.ToList())).ToList();
        Rows.RemoveAll(groups.Where(g => g.Rows.Count < 2).SelectMany(g => g.Rows).ToHashSet());
        foreach (var g in groups.Where(g => g.Rows.Count >= 2)) g.Group.Count = g.Rows.Count;
    }
}

// ======================================================================== Downloads tidy

public sealed class TidyRowVm : CheckRowVm
{
    public TidyRowVm(TidyItem item, Action onChanged) : base(item.Path, false, item.Size, item.LastWriteUtc, onChanged)
    {
        Item = item;
        SetCheckedSilently(true);
    }

    public TidyItem Item { get; }
    public string ReasonText => Item.Reason switch
    {
        TidyReason.InstallerOfInstalledApp => "Installer",
        TidyReason.AlreadyExtracted => "Extracted archive",
        TidyReason.DownloadedTwice => "Downloaded twice",
        _ => "Unfinished",
    };
    public string Detail => Item.Detail;
}

/// <summary>Downloads that are no longer needed</summary>
public sealed class DownloadsTidyViewModel : FinderPageViewModel<TidyRowVm>
{
    public DownloadsTidyViewModel() : base(DownloadsTidy.DefaultFolder) { }

    public override string Title => "Downloads tidy";
    public override string Glyph => "";

    protected override string[] CsvHeader => new[] { "Reason", "Detail", "Path", "Size (B)", "Size", "Modified" };
    protected override string[] CsvRow(TidyRowVm r) => new[]
    {
        r.ReasonText, r.Detail, r.Path, r.Size.ToString(), ByteSize.Format(r.Size), r.LastWriteUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm"),
    };

    protected override Task<List<TidyRowVm>> SearchAsync(string root, CancellationToken ct)
    {
        var excl = Exclusions;
        return Task.Run(() =>
        {
            var apps = Purgia.Core.SystemTools.InstalledApps.List();
            return DownloadsTidy.Find(root, apps.Select(a => a.Name), ct, p => Progress.CurrentPath = p, excl, apps.Select(a => (a.Name, a.Version)))
                .OrderBy(i => i.Reason).ThenByDescending(i => i.Size)
                .Select(i => new TidyRowVm(i, UpdateSelection)).ToList();
        }, ct);
    }
}
