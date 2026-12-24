using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Windows.Input;
using Purgia.Core.Recovery;
using Purgia.Core.Util;
using Purgia.Wpf.Mvvm;
using Purgia.Wpf.Services;

namespace Purgia.Wpf.ViewModels;

public sealed class UnsavedRowVm : CheckRowVm
{
    private string _status = "";

    public UnsavedRowVm(UnsavedItem item, Action onChanged) : base(item.Path, false, item.Size, item.LastWriteUtc, onChanged) => Item = item;
    public UnsavedItem Item { get; }
    public string App => Item.App;
    public string Kind => Item.Kind;
    public string SuggestedName => Item.SuggestedName;
    public string Status { get => _status; set => SetProperty(ref _status, value); }
}

/// <summary>Work that was never saved - automatic backups of Office, Notepad, editors and Photoshop</summary>
public sealed class UnsavedWorkViewModel : PageViewModel
{
    private string _summary = "Finds documents that were never saved or were lost when an application crashed – from the automatic backups the applications keep.";
    private UnsavedRowVm? _selected;

    public UnsavedWorkViewModel()
    {
        SearchCommand = new AsyncCommand(SearchAsync, () => IsIdle);
        OpenCommand = new RelayCommand(OpenCopy, () => IsIdle && Selected is not null);
        SaveCommand = new AsyncCommand(SaveAsync, () => IsIdle && Rows.Any(r => r.IsChecked));
        CheckAllCommand = new RelayCommand(() => { foreach (var r in Rows) r.IsChecked = true; });
        CheckNoneCommand = new RelayCommand(() => { foreach (var r in Rows) r.IsChecked = false; });
        ShowInExplorerCommand = new RelayCommand(o => { if (o is CheckRowVm r) Dialogs.ShowInExplorer(r.Path); });
    }

    public override string Title => "Unsaved work";
    public override string Glyph => ""; // save

    public ObservableCollection<UnsavedRowVm> Rows { get; } = new();
    public string Summary { get => _summary; private set => SetProperty(ref _summary, value); }
    public UnsavedRowVm? Selected { get => _selected; set => SetProperty(ref _selected, value); }
    public ICommand SearchCommand { get; }
    public ICommand OpenCommand { get; }
    public ICommand SaveCommand { get; }
    public ICommand CheckAllCommand { get; }
    public ICommand CheckNoneCommand { get; }
    public ICommand ShowInExplorerCommand { get; }

    public override void OnActivated()
    {
        if (Rows.Count == 0 && SearchCommand.CanExecute(null)) SearchCommand.Execute(null);
    }

    private void Changed() => CommandManager.InvalidateRequerySuggested();

    private async Task SearchAsync()
    {
        Rows.Clear();
        await RunBusyAsync("Looking for automatic backups…", async ct =>
        {
            var items = await Task.Run(() => UnsavedWork.Find(ct), ct);
            foreach (var i in items) Rows.Add(new UnsavedRowVm(i, Changed));
            Summary = items.Count == 0
                ? "No automatic backups were found – applications delete them after a normal save or close."
                : $"{items.Count:N0} backups from {string.Join(", ", items.Select(i => i.App).Distinct())}. Save a copy before you open the application again – it may delete its backups.";
            StatusText = "Search finished.";
        });
    }

    /// <summary>Opens a copy, never the backup itself - the application could delete or change it</summary>
    private void OpenCopy()
    {
        if (Selected is not { } r) return;
        try
        {
            var folder = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "Purgia unsaved work");
            var copy = UnsavedWork.Restore(r.Item, folder);
            var open = r.Item.IsText
                ? new ProcessStartInfo(SystemExe.Find("notepad.exe")) { ArgumentList = { copy } } // a script would run, not open
                : new ProcessStartInfo(copy) { UseShellExecute = true };
            Process.Start(open)?.Dispose();
            r.Status = "Opened a copy";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            Dialogs.Error(ex.Message);
        }
    }

    private async Task SaveAsync()
    {
        if (Dialogs.PickFolder(null, "Where to save the rescued documents") is not { } target) return;
        var rows = Rows.Where(r => r.IsChecked).ToList();
        int ok = 0;
        await RunBusyAsync("Saving copies…", async ct =>
        {
            foreach (var r in rows)
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    var path = await Task.Run(() => UnsavedWork.Restore(r.Item, target), ct);
                    r.Status = "✓ " + System.IO.Path.GetFileName(path);
                    r.IsChecked = false;
                    ok++;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { r.Status = "Error: " + ex.Message; }
            }
            StatusText = $"Saved {ok} of {rows.Count} documents.";
            LiveLog.Done(StatusText);
        });
        if (ok > 0) Dialogs.OpenFolder(target);
    }
}
