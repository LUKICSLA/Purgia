using System.ComponentModel;

namespace Purgia.Wpf.Mvvm;

/// <summary>Suspends grouping during bulk adds (DeferRefresh breaks the DataGrid)</summary>
public sealed class GroupingSuspender : IDisposable
{
    private readonly ICollectionView _view;
    private readonly List<GroupDescription> _saved;

    public GroupingSuspender(ICollectionView view)
    {
        _view = view;
        _saved = view.GroupDescriptions.ToList();
        view.GroupDescriptions.Clear();
    }

    public void Dispose()
    {
        foreach (var g in _saved) _view.GroupDescriptions.Add(g);
    }
}
