using System.Windows.Input;
using Purgia.Core.Analysis;
using Purgia.Core.IO;
using Purgia.Core.Util;
using Purgia.Wpf.Mvvm;
using Purgia.Wpf.Services;

namespace Purgia.Wpf.ViewModels;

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

        var shredder = new FileShredder(new PathFilter(Exclusions));
        await RunBusyAsync("Securely deleting…", async ct =>
        {
            LiveLog.Section($"Secure deletion of {rows.Count} files");
            await Task.Run(() => shredder.Run(rows.Select(r => (r.Path, r.Size)).ToList(), ct), ct);
            StatusText = shredder.Status;
        }, progressProbe: () => shredder.Share);
        // also what was deleted before a cancel
        var gone = shredder.Gone.ToHashSet(StringComparer.OrdinalIgnoreCase);
        Rows.RemoveAll(rows.Where(r => gone.Contains(r.Path)).ToHashSet());
        App.AddStats(shredder.FreedBytes, shredder.Gone.Count);
        UpdateSelection();
        var notes = shredder.Notes().ToList();
        if (shredder.Errors.Count > 0) notes.Add("Could not delete (file in use, protected or excluded):\n\n" + Dialogs.List(shredder.Errors));
        if (notes.Count > 0) Dialogs.Info(string.Join("\n\n", notes));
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
