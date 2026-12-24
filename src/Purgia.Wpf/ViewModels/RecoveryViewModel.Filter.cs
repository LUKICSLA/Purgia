using System.Runtime.CompilerServices;
using System.Windows.Input;
using Purgia.Core.Recovery;
using Purgia.Core.Util;

namespace Purgia.Wpf.ViewModels;

public partial class RecoveryViewModel
{
    private RecoveryFilter _filter = new();

    private bool Matches(RecoveryRowVm r) => _filter.Matches(r.File, DateTime.UtcNow) && _contentHits?.Contains(r.File) != false;

    private void SetFilter(RecoveryFilter filter, [CallerMemberName] string property = "")
    {
        if (filter == _filter) return;
        _filter = filter;
        OnPropertyChanged(property);
        Refilter();
    }

    private HashSet<DeletedFile>? _contentHits;
    private string _contentQuery = "";
    private volatile string _contentStatus = "";

    /// <summary>Text the deleted files must contain; empty = no content filter</summary>
    public string ContentQuery
    {
        get => _contentQuery;
        set
        {
            if (!SetProperty(ref _contentQuery, value ?? "")) return;
            if (_contentQuery.Length == 0 && _contentHits is not null) { _contentHits = null; Refilter(); }
        }
    }

    /// <summary>Reads the shown files and keeps those that contain the text</summary>
    private async Task SearchContentAsync()
    {
        if (_volume is not { } vol || ContentQuery.Trim().Length == 0) return;
        var query = ContentQuery.Trim();
        _contentHits = null;
        View.Refresh();
        var files = View.Cast<RecoveryRowVm>().Select(r => r.File).Where(ContentSearch.CanSearch).ToList();
        var hits = new HashSet<DeletedFile>();
        double? share = null;
        await RunBusyAsync($"Searching the content of {files.Count:N0} files…", async ct =>
        {
            await Task.Run(() => ContentSearch.Find(vol, files, query, hits, (status, done) => { _contentStatus = status; share = done; }, ct), ct);
            StatusText = $"“{query}” found in {hits.Count:N0} of {files.Count:N0} files.";
            LiveLog.Done(StatusText);
        }, () => _contentStatus, () => share);
        _contentHits = hits;
        Refilter();
    }

    private void Refilter()
    {
        View.Refresh();
        UpdateSelection();
    }

    private void UpdateSelection()
    {
        var sel = Rows.Where(r => r.IsChecked).ToList();
        int visible = View.Cast<object>().Count();
        SelectionText = $"Shown: {visible:N0} of {Rows.Count:N0}" + (sel.Count > 0 ? $" · selected {sel.Count:N0} ({ByteSize.Format(sel.Sum(r => r.Size))})" : "");
        CommandManager.InvalidateRequerySuggested();
    }
}
