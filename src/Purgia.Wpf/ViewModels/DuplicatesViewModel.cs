using System.ComponentModel;
using System.Windows.Data;
using System.Windows.Input;
using Purgia.Core.Analysis;
using Purgia.Core.IO;
using Purgia.Core.Util;
using Purgia.Wpf.Mvvm;
using Purgia.Wpf.Services;

namespace Purgia.Wpf.ViewModels;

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
            Dialogs.Info($"Linked {ok:N0} of {rows.Count:N0} copies.\n\nFailed:\n" + Dialogs.List(errors, 8));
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
