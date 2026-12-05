using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.Windows.Input;
using Purgia.Core.Analysis;
using Purgia.Core.Util;
using Purgia.Wpf.Mvvm;
using Purgia.Wpf.Services;

namespace Purgia.Wpf.ViewModels;

public sealed class PhotoRowVm : CheckRowVm
{
    private PhotoInfo _info;
    private string _status = "";

    public PhotoRowVm(PhotoInfo info, Action onChanged) : base(info.Path, false, info.Size, info.LastWriteUtc, onChanged)
    {
        _info = info;
        SetCheckedSilently(info.HasLocation);
    }

    public PhotoInfo Info
    {
        get => _info;
        set { _info = value; OnPropertyChanged(); OnPropertyChanged(nameof(LocationText)); OnPropertyChanged(nameof(Camera)); OnPropertyChanged(nameof(TakenText)); }
    }
    public string LocationText => Info.Latitude is { } la && Info.Longitude is { } lo
        ? string.Create(CultureInfo.InvariantCulture, $"{la:0.0000}, {lo:0.0000}")
        : Info.XmpLocation ? "yes (XMP)" : "–";
    public string Camera => Info.Camera;
    public string TakenText => Info.Taken?.ToString("d MMM yyyy HH:mm") ?? "";
    public string Status { get => _status; set => SetProperty(ref _status, value); }
}

/// <summary>Photos that reveal where they were taken - location removed without touching the picture</summary>
public sealed class PhotoPrivacyViewModel : PageViewModel
{
    private string _folder = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures);
    private bool _onlyWithLocation = true;
    private string _summary = "";
    private PhotoRowVm? _selected;
    private volatile string _live = "";

    public PhotoPrivacyViewModel()
    {
        BrowseCommand = new RelayCommand(() => { if (Dialogs.PickFolder(Folder, "Folder with photos") is { } f) Folder = f; }, () => IsIdle);
        SearchCommand = new AsyncCommand(SearchAsync, () => IsIdle && Directory.Exists(Folder));
        RemoveLocationCommand = new AsyncCommand(() => ApplyAsync(false), () => IsIdle && Rows.Any(r => r.IsChecked));
        RemoveAllCommand = new AsyncCommand(() => ApplyAsync(true), () => IsIdle && Rows.Any(r => r.IsChecked));
        ShowOnMapCommand = new RelayCommand(ShowOnMap, () => Selected?.Info.Latitude is not null);
        CheckAllCommand = new RelayCommand(() => { foreach (var r in Rows) r.IsChecked = true; });
        CheckNoneCommand = new RelayCommand(() => { foreach (var r in Rows) r.IsChecked = false; });
        ShowInExplorerCommand = new RelayCommand(o => { if (o is CheckRowVm r) Dialogs.ShowInExplorer(r.Path); });
    }

    public override string Title => "Photo privacy";
    public override string Glyph => ""; // map pin

    public ObservableCollection<PhotoRowVm> Rows { get; } = new();
    public string Folder { get => _folder; set => SetProperty(ref _folder, value); }
    public bool OnlyWithLocation { get => _onlyWithLocation; set => SetProperty(ref _onlyWithLocation, value); }
    public string Summary { get => _summary; private set => SetProperty(ref _summary, value); }
    public PhotoRowVm? Selected { get => _selected; set => SetProperty(ref _selected, value); }

    public ICommand BrowseCommand { get; }
    public ICommand SearchCommand { get; }
    public ICommand RemoveLocationCommand { get; }
    public ICommand RemoveAllCommand { get; }
    public ICommand ShowOnMapCommand { get; }
    public ICommand CheckAllCommand { get; }
    public ICommand CheckNoneCommand { get; }
    public ICommand ShowInExplorerCommand { get; }

    private void UpdateSummary()
    {
        int withLocation = Rows.Count(r => r.Info.HasLocation);
        Summary = $"{Rows.Count:N0} photos · {withLocation:N0} reveal where they were taken · selected {Rows.Count(r => r.IsChecked):N0}";
        CommandManager.InvalidateRequerySuggested();
    }

    private async Task SearchAsync()
    {
        var folder = Folder;
        bool only = OnlyWithLocation;
        Rows.Clear();
        await RunBusyAsync("Reading photos…", async ct =>
        {
            var found = await Task.Run(() => PhotoMetadata.Scan(folder, only, ct, p => _live = p), ct);
            foreach (var p in found.OrderByDescending(p => p.Taken ?? p.LastWriteUtc)) Rows.Add(new PhotoRowVm(p, UpdateSummary));
            UpdateSummary();
            StatusText = "Search finished.";
        }, () => _live);
    }

    private async Task ApplyAsync(bool all)
    {
        var rows = Rows.Where(r => r.IsChecked).ToList();
        var what = all
            ? "remove ALL metadata (location, camera, date taken, author, comments)"
            : "remove the location (GPS)";
        if (!Dialogs.Confirm($"{(all ? "Remove all metadata from" : "Remove location from")} {rows.Count:N0} photos?\n\nPurgia will {what}. " +
                             "The picture itself is not re-encoded, so the quality stays exactly the same; orientation and color profile are kept. " +
                             "This changes the original files and cannot be undone – keep a copy if you need the data.",
                all ? "Remove all metadata" : "Remove location"))
            return;
        int ok = 0;
        var errors = new List<string>();
        await RunBusyAsync("Editing photos…", async ct =>
        {
            foreach (var r in rows)
            {
                ct.ThrowIfCancellationRequested();
                _live = r.Path;
                try
                {
                    bool changed = await Task.Run(() => PhotoMetadata.Apply(r.Path, all), ct);
                    if (PhotoMetadata.Inspect(r.Path) is { } info) r.Info = info;
                    r.Status = changed ? (all ? "✓ All metadata removed" : "✓ Location removed") : "Nothing to remove";
                    r.IsChecked = false;
                    if (changed) ok++;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    r.Status = "Error: " + ex.Message;
                    errors.Add($"{r.Name}: {ex.Message}");
                }
            }
            UpdateSummary();
            StatusText = $"Edited {ok:N0} of {rows.Count:N0} photos.";
            LiveLog.Done(StatusText);
        }, () => _live);
        if (errors.Count > 0) Dialogs.Info("Could not edit (read-only or in use):\n\n" + string.Join("\n", errors.Take(10)));
    }

    private void ShowOnMap()
    {
        if (Selected?.Info is not { Latitude: { } la, Longitude: { } lo }) return;
        var url = string.Create(CultureInfo.InvariantCulture, $"https://www.openstreetmap.org/?mlat={la:0.000000}&mlon={lo:0.000000}#map=16/{la:0.000000}/{lo:0.000000}");
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true })?.Dispose(); }
        catch (Exception ex) { Dialogs.Error(ex.Message); }
    }
}
