using Purgia.Core.Analysis;
using Purgia.Core.Util;

namespace Purgia.Wpf.ViewModels;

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
