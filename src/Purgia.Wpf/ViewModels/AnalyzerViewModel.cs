using System.Collections.ObjectModel;
using System.Windows.Input;
using Purgia.Core.Analysis;
using Purgia.Core.IO;
using Purgia.Core.Util;
using Purgia.Wpf.Mvvm;
using Purgia.Wpf.Services;

namespace Purgia.Wpf.ViewModels;

public sealed class DirNodeVm : ObservableObject
{
    private ObservableCollection<DirNodeVm>? _children;
    private bool _isExpanded;
    private bool _isSelected;

    public DirNodeVm(DirNode node, DirNodeVm? parent, Snapshot? previous = null)
    {
        Node = node;
        Parent = parent;
        Previous = previous;
        Depth = parent is null ? 0 : parent.Depth + 1;
    }

    /// <summary>Previous analysis</summary>
    public Snapshot? Previous { get; }
    public int Depth { get; }

    /// <summary>Size change; null = unknown</summary>
    public long? Delta
    {
        get
        {
            if (Previous is null || Node.Kind != NodeKind.Directory || Depth > SnapshotStore.MaxDepth) return null;
            return Previous.Sizes.TryGetValue(Node.FullPath, out var before) ? Node.Size - before : Node.Size;
        }
    }

    public string DeltaText
    {
        get
        {
            if (Delta is not { } d) return "";
            if (Previous is not null && !Previous.Sizes.ContainsKey(Node.FullPath)) return "new";
            if (Math.Abs(d) < 1024 * 1024) return "";
            return (d > 0 ? "+" : "−") + ByteSize.Format(Math.Abs(d));
        }
    }

    public string DeltaKind => Delta is not { } d || DeltaText.Length == 0 ? "none" : DeltaText == "new" || d > 0 ? "up" : "down";

    public DirNode Node { get; }
    public DirNodeVm? Parent { get; }

    public string Name => Node.Name;
    public string FullPath => Node.FullPath;
    public long Size => Node.Size;
    public string SizeText => ByteSize.Format(Node.Size);
    public double Share => Node.ShareOfParent;
    public string ShareText => Parent is null ? "100 %" : $"{Share:P1}";
    public string FilesText => Node.Kind == NodeKind.File ? "" : $"{Node.FileCount:N0}";
    public DateTime LastWriteUtc => Node.LastWriteUtc;
    public NodeKind Kind => Node.Kind;
    public bool IsDirectory => Node.Kind == NodeKind.Directory;
    public bool CanDelete => Node.Kind != NodeKind.SmallFiles && Parent is not null;

    public string Glyph => Node.Kind switch
    {
        NodeKind.Directory => "\uE8B7",
        NodeKind.SmallFiles => "\uE8A9",
        _ => "\uE8A5",
    };

    public ObservableCollection<DirNodeVm> Children =>
        _children ??= new ObservableCollection<DirNodeVm>(Node.Children.Select(c => new DirNodeVm(c, this, Previous)));

    public bool IsExpanded { get => _isExpanded; set => SetProperty(ref _isExpanded, value); }
    public bool IsSelected { get => _isSelected; set => SetProperty(ref _isSelected, value); }

    /// <summary>Recalculates sizes upwards</summary>
    public void RemoveChild(DirNodeVm child)
    {
        Children.Remove(child);
        Node.Children.Remove(child.Node);
        long bytes = child.Node.Size, files = child.Node.FileCount;
        for (var p = this; p is not null; p = p.Parent)
        {
            p.Node.Size -= bytes;
            p.Node.FileCount -= files;
            p.RaiseSizeChanged();
            if (p._children is not null)
                foreach (var c in p._children) c.OnPropertyChanged(nameof(Share));
        }
    }

    private void RaiseSizeChanged()
    {
        OnPropertyChanged(nameof(Size));
        OnPropertyChanged(nameof(SizeText));
        OnPropertyChanged(nameof(Share));
        OnPropertyChanged(nameof(ShareText));
        OnPropertyChanged(nameof(FilesText));
        OnPropertyChanged(nameof(DeltaText));
        OnPropertyChanged(nameof(DeltaKind));
    }
}

public sealed class GrowthRowVm
{
    public required GrowthItem Item { get; init; }
    public string Path => Item.Path;
    public long Delta => Item.Delta;
    public string DeltaText => "+" + ByteSize.Format(Item.Delta);
    public string BeforeText => Item.Before == 0 ? "—" : ByteSize.Format(Item.Before);
    public string NowText => ByteSize.Format(Item.Now);
}

public sealed class ExtensionRowVm
{
    public required string Extension { get; init; }
    public long Bytes { get; init; }
    public long Count { get; init; }
    public double Share { get; init; }
}

public sealed class AnalyzerViewModel : PageViewModel
{
    private string _rootPath = "";
    private DirNodeVm? _selected;
    private DirNodeVm? _treemapNode;
    private AnalyzeProgress? _progress;

    public AnalyzerViewModel()
    {
        var sys = Path.GetPathRoot(Environment.GetFolderPath(Environment.SpecialFolder.Windows));
        _rootPath = string.IsNullOrEmpty(sys) ? "C:\\" : sys;

        AnalyzeCommand = new AsyncCommand(AnalyzeAsync, () => IsIdle && !string.IsNullOrWhiteSpace(RootPath));
        BrowseCommand = new RelayCommand(() => { if (Dialogs.PickFolder(RootPath) is { } p) RootPath = p; }, () => IsIdle);
        ShowInExplorerCommand = new RelayCommand(() => { if (Selected is { } s) Dialogs.ShowInExplorer(s.FullPath); }, () => Selected is not null);
        DeleteCommand = new AsyncCommand(DeleteSelectedAsync, () => IsIdle && Selected is { CanDelete: true });
        UpCommand = new RelayCommand(() => { if (TreemapNode?.Parent is { } p) SelectNode(p); }, () => TreemapNode?.Parent is not null);
        DrillCommand = new RelayCommand(o => { if (o is DirNodeVm n) SelectNode(n); });
        GoToPathCommand = new RelayCommand(o => { if (o is GrowthRowVm g && FindNode(g.Path) is { } n) SelectNode(n); });
    }

    public override string Title => "Disk analyzer";
    public override string Glyph => "\uEB05";

    public string RootPath { get => _rootPath; set => SetProperty(ref _rootPath, value); }

    public IEnumerable<string> Drives => LocalDrives.Get().Where(d => d.Ready).Select(d => d.Name);

    public ObservableCollection<DirNodeVm> Roots { get; } = new();
    public ObservableCollection<ExtensionRowVm> Extensions { get; } = new();
    public ObservableCollection<GrowthRowVm> Growth { get; } = new();

    private string _comparisonText = "Changes are shown from the second analysis of the same folder.";
    public string ComparisonText { get => _comparisonText; private set => SetProperty(ref _comparisonText, value); }

    public DirNodeVm? Selected
    {
        get => _selected;
        set
        {
            if (!SetProperty(ref _selected, value)) return;
            // treemap shows the selected folder (file -> parent)
            if (value is not null) TreemapNode = value.IsDirectory ? value : value.Parent ?? value;
        }
    }

    public DirNodeVm? TreemapNode { get => _treemapNode; private set => SetProperty(ref _treemapNode, value); }

    public ICommand AnalyzeCommand { get; }
    public ICommand BrowseCommand { get; }
    public ICommand ShowInExplorerCommand { get; }
    public ICommand DeleteCommand { get; }
    public ICommand UpCommand { get; }
    public ICommand DrillCommand { get; }
    public ICommand GoToPathCommand { get; }

    /// <summary>Finds a node by path</summary>
    private DirNodeVm? FindNode(string path)
    {
        var node = Roots.FirstOrDefault();
        while (node is not null)
        {
            if (string.Equals(node.FullPath, path, StringComparison.OrdinalIgnoreCase)) return node;
            node = node.Children.FirstOrDefault(c => c.IsDirectory &&
                path.StartsWith(c.FullPath.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(c.FullPath, path, StringComparison.OrdinalIgnoreCase));
        }
        return null;
    }

    /// <summary>Selects and expands to a node</summary>
    public void SelectNode(DirNodeVm node)
    {
        for (var p = node.Parent; p is not null; p = p.Parent) p.IsExpanded = true;
        node.IsSelected = true;
        Selected = node;
    }

    private async Task AnalyzeAsync()
    {
        var root = RootPath.Trim();
        if (!Directory.Exists(root))
        {
            Dialogs.Error($"Folder does not exist: {root}");
            return;
        }

        Roots.Clear();
        Extensions.Clear();
        Growth.Clear();
        Selected = null;
        TreemapNode = null;

        var progress = _progress = new AnalyzeProgress();
        long smallLimit = Math.Max(0, App.Settings.AnalyzerGroupSmallFilesKb) * 1024L;

        await RunBusyAsync("Analyzing disk usage…", async ct =>
        {
            var result = await Task.Run(() => DiskAnalyzer.Analyze(root, smallLimit, progress, ct), ct);

            // comparison with the previous analysis
            var (previous, growth) = await Task.Run(() =>
            {
                var before = SnapshotStore.Load(result.Root.FullPath, result.FromTable);
                var current = SnapshotStore.Create(result.Root, result.FromTable);
                SnapshotStore.Save(current);
                return (before, before is null ? [] : SnapshotStore.TopGrowth(before, current, 40, 10L * 1024 * 1024));
            }, ct);
            if (previous is not null)
            {
                foreach (var g in growth)
                    Growth.Add(new GrowthRowVm { Item = g });
                previous.Sizes.TryGetValue(result.Root.FullPath, out var beforeTotal);
                long diff = result.Root.Size - beforeTotal;
                ComparisonText = $"Compared with the analysis from {previous.CreatedUtc.ToLocalTime():d MMM yyyy HH:mm}: total {(diff >= 0 ? "+" : "−")}{ByteSize.Format(Math.Abs(diff))}. " +
                                 (Growth.Count == 0 ? "No folder grew by more than 10 MB." : "Folders with the largest growth (double-click shows it in the tree):");
                LiveLog.Info(ComparisonText);
            }
            else ComparisonText = "This is the first " + (result.FromTable ? "fast scan" : "analysis") + " of this folder – next time you will see what has grown.";

            var rootVm = new DirNodeVm(result.Root, null, previous) { IsExpanded = true };
            Roots.Add(rootVm);
            SelectNode(rootVm);

            long total = Math.Max(1, result.Root.Size);
            foreach (var e in result.Extensions.Take(100))
                Extensions.Add(new ExtensionRowVm { Extension = e.Extension, Bytes = e.Bytes, Count = e.Count, Share = (double)e.Bytes / total });

            StatusText = $"{ByteSize.Format(result.Root.Size)} in {result.Root.FileCount:N0} files and {result.Root.DirCount:N0} folders · {result.Duration.TotalSeconds:0.0} s" +
                         (result.FromTable ? " · fast scan" : "") +
                         (result.Skipped.Count > 0 ? $" · skipped virtualized folders: {result.Skipped.Count}" : "");
        },
        () => $"{progress.Files:N0} files · {ByteSize.Format(progress.Bytes)} · {progress.CurrentPath}");
    }

    private async Task DeleteSelectedAsync()
    {
        if (Selected is not { CanDelete: true } node || node.Parent is not { } parent) return;
        bool recycle = App.Settings.UseRecycleBinForTools;
        if (!PathSafety.CanUserDelete(node.FullPath, node.IsDirectory, out var reason))
        {
            Dialogs.Error($"Purgia will not delete this item ({reason}).");
            return;
        }
        var what = node.IsDirectory ? "folder" : "file";
        if (!Dialogs.Confirm($"{(recycle ? "Move to Recycle Bin" : "Permanently delete")} {what}\n{node.FullPath}\n({node.SizeText})?"))
            return;

        App.ReloadSettings(); // another window may have added an exclusion
        FileOps.Outcome? outcome = null;
        await RunBusyAsync("Deleting…", async ct =>
        {
            var item = new FileOps.Item(node.FullPath, node.IsDirectory, node.Size);
            outcome = await Task.Run(() => FileOps.Delete(new[] { item }, recycle, ct), ct);
            if (outcome.Deleted.Count > 0)
            {
                App.AddStats(outcome.BytesFreed, outcome.Deleted.Count);
                parent.RemoveChild(node);
                TreemapNode = null; // forces the map to redraw
                SelectNode(parent);
            }
            StatusText = FileOps.Summarize(outcome, recycle).Split('\n')[0];
        });
        if (outcome is { Errors.Count: > 0 }) Dialogs.Info(FileOps.Summarize(outcome, recycle));
    }
}
