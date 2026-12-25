using Purgia.Core.Analysis;
using Purgia.Wpf.Services;

namespace Purgia.Wpf.ViewModels;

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
