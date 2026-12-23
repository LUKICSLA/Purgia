using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;

namespace Purgia.Wpf.Mvvm;

/// <summary>List that tells the view about many changes once; thousands of single notifications freeze a DataGrid</summary>
public sealed class BulkCollection<T> : ObservableCollection<T>
{
    public void ReplaceAll(IEnumerable<T> items)
    {
        var list = items.ToList(); // may read from this collection
        CheckReentrancy();
        Items.Clear();
        foreach (var i in list) Items.Add(i);
        RaiseReset();
    }

    public void AddRange(IEnumerable<T> items) => ReplaceAll(Items.Concat(items));

    /// <summary>One pass, also for thousands of items; a few keep the scroll position of the view</summary>
    public void RemoveAll(IReadOnlySet<T> gone)
    {
        if (gone.Count == 0) return;
        if (gone.Count <= 20) foreach (var i in gone) Remove(i);
        else ReplaceAll(Items.Where(i => !gone.Contains(i)));
    }

    private void RaiseReset()
    {
        OnPropertyChanged(new PropertyChangedEventArgs(nameof(Count)));
        OnPropertyChanged(new PropertyChangedEventArgs("Item[]"));
        OnCollectionChanged(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset));
    }
}
