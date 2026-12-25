using System.Collections.ObjectModel;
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
        : Info.XmpLocation ? "yes (XMP)" : "-";
    public string Camera => Info.Camera;
    public string TakenText => Info.Taken?.ToString("d MMM yyyy HH:mm") ?? "";
    public string Status { get => _status; set => SetProperty(ref _status, value); }
}

public sealed class DocMetaRowVm : CheckRowVm
{
    private DocMeta _meta;
    private string _status = "";

    public DocMetaRowVm(DocMeta meta, Action onChanged) : base(meta.Path, false, meta.Size, meta.LastWriteUtc, onChanged)
    {
        _meta = meta;
        SetCheckedSilently(meta.HasPersonal && CanCheck);
    }

    public DocMeta Meta
    {
        get => _meta;
        set { _meta = value; OnPropertyChanged(); OnPropertyChanged(nameof(Reveals)); OnPropertyChanged(nameof(Kind)); OnPropertyChanged(nameof(Fields)); OnPropertyChanged(nameof(Warnings)); OnPropertyChanged(nameof(HasWarnings)); }
    }
    /// <summary>Checked together with others; a signed file only when the user picks it</summary>
    public bool CanCheck => Meta is { CanClean: true, Signed: false };
    public string Kind => Meta.Kind;
    public string Reveals => Meta.Error is { } e ? "Cannot read: " + e : Meta.Reveals;
    public IReadOnlyList<MetaField> Fields => Meta.Fields;
    public IReadOnlyList<string> Warnings => Meta.Warnings;
    public bool HasWarnings => Meta.Warnings.Count > 0;
    public string Status { get => _status; set => SetProperty(ref _status, value); }
}

/// <summary>Photos that reveal where they were taken, and documents that reveal who wrote them - metadata removed without touching the content</summary>
public sealed class PhotoPrivacyViewModel : PageViewModel
{
    private string _folder = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures);
    private bool _onlyWithLocation = true;
    private string _summary = "";
    private PhotoRowVm? _selected;
    private volatile string _live = "";
    private string _docFolder = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
    private bool _onlyPersonal = true;
    private string _docSummary = "";
    private DocMetaRowVm? _selectedDoc;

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

        DocBrowseCommand = new RelayCommand(() => { if (Dialogs.PickFolder(DocFolder, "Folder with documents") is { } f) DocFolder = f; }, () => IsIdle);
        DocAddFilesCommand = new AsyncCommand(AddDocFilesAsync, () => IsIdle);
        DocSearchCommand = new AsyncCommand(SearchDocsAsync, () => IsIdle && Directory.Exists(DocFolder));
        DocCleanCommand = new AsyncCommand(CleanDocsAsync, () => IsIdle && DocRows.Any(r => r.IsChecked));
        DocCheckAllCommand = new RelayCommand(() => { foreach (var r in DocRows) if (r.CanCheck) r.IsChecked = true; });
        DocCheckNoneCommand = new RelayCommand(() => { foreach (var r in DocRows) r.IsChecked = false; });
    }

    public override string Title => "Metadata privacy";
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

    public ObservableCollection<DocMetaRowVm> DocRows { get; } = new();
    public string DocFolder { get => _docFolder; set => SetProperty(ref _docFolder, value); }
    public bool OnlyPersonal { get => _onlyPersonal; set => SetProperty(ref _onlyPersonal, value); }
    public string DocSummary { get => _docSummary; private set => SetProperty(ref _docSummary, value); }
    public DocMetaRowVm? SelectedDoc { get => _selectedDoc; set => SetProperty(ref _selectedDoc, value); }

    public ICommand DocBrowseCommand { get; }
    public ICommand DocAddFilesCommand { get; }
    public ICommand DocSearchCommand { get; }
    public ICommand DocCleanCommand { get; }
    public ICommand DocCheckAllCommand { get; }
    public ICommand DocCheckNoneCommand { get; }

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
            ? "remove ALL metadata (location, camera, date taken, author, comments). Pictures and videos attached inside the photo file (HDR data, depth, motion photo) carry their own metadata and are removed too"
            : "remove the location (GPS)";
        if (!Dialogs.Confirm($"{(all ? "Remove all metadata from" : "Remove location from")} {rows.Count:N0} photos?\n\nPurgia will {what}. " +
                             "The picture itself is not re-encoded, so the quality stays exactly the same; orientation and color profile are kept. " +
                             "This changes the original files and cannot be undone - keep a copy if you need the data.",
                all ? "Remove all metadata" : "Remove location"))
            return;
        int ok = 0;
        var errors = new List<string>();
        int done = 0;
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
                done++;
            }
            UpdateSummary();
            StatusText = $"Edited {ok:N0} of {rows.Count:N0} photos.";
            LiveLog.Done(StatusText);
        }, () => _live, () => (double)done / rows.Count);
        if (errors.Count > 0) Dialogs.Info("Could not edit (read-only or in use):\n\n" + Dialogs.List(errors));
    }

    private void UpdateDocSummary()
    {
        int personal = DocRows.Count(r => r.Meta.HasPersonal);
        DocSummary = $"{DocRows.Count:N0} files · {personal:N0} reveal a person or company · selected {DocRows.Count(r => r.IsChecked):N0}";
        CommandManager.InvalidateRequerySuggested();
    }

    private async Task SearchDocsAsync()
    {
        var folder = DocFolder;
        bool only = OnlyPersonal;
        DocRows.Clear();
        SelectedDoc = null;
        await RunBusyAsync("Reading documents…", async ct =>
        {
            var found = await Task.Run(() => DocumentMetadata.Scan(folder, only, ct, p => _live = p), ct);
            foreach (var m in found.OrderByDescending(m => m.HasPersonal).ThenByDescending(m => m.LastWriteUtc)) DocRows.Add(new DocMetaRowVm(m, UpdateDocSummary));
            UpdateDocSummary();
            SelectedDoc = DocRows.FirstOrDefault();
            StatusText = "Search finished.";
        }, () => _live);
    }

    private async Task AddDocFilesAsync()
    {
        var files = Dialogs.OpenFiles("Select documents", "Documents and pictures|*.pdf;*.docx;*.docm;*.dotx;*.xlsx;*.xlsm;*.pptx;*.ppsx;*.vsdx;*.doc;*.xls;*.ppt;*.msg;*.odt;*.ods;*.odp;*.odg;*.jpg;*.jpeg;*.png;*.webp|All files|*.*");
        if (files.Length == 0) return;
        await RunBusyAsync("Reading documents…", async ct =>
        {
            foreach (var f in files.Where(DocumentMetadata.IsSupported))
            {
                ct.ThrowIfCancellationRequested();
                if (DocRows.Any(r => string.Equals(r.Path, f, StringComparison.OrdinalIgnoreCase))) continue;
                _live = f;
                if (await Task.Run(() => DocumentMetadata.Inspect(f), ct) is { } m) DocRows.Insert(0, new DocMetaRowVm(m, UpdateDocSummary));
            }
            UpdateDocSummary();
            SelectedDoc = DocRows.FirstOrDefault();
        }, () => _live);
    }

    private async Task CleanDocsAsync()
    {
        var rows = DocRows.Where(r => r.IsChecked).ToList();
        int signed = rows.Count(r => r.Meta.Signed);
        if (!Dialogs.Confirm($"Remove personal metadata from {rows.Count:N0} files?\n\n" +
                             "Purgia removes author, last saved by, company, manager, comment and change authors, custom fields, embedded previews and picture EXIF/XMP. " +
                             "The text, tables, pictures and formatting stay untouched and the file date is kept. " +
                             "This changes the original files and cannot be undone - keep a copy if you need the data." +
                 (signed == 0 ? "" : $"\n\nDigitally signed files: {signed:N0}. Their signatures will no longer be valid."),
                "Remove personal metadata"))
            return;
        int ok = 0;
        var errors = new List<string>();
        int done = 0;
        await RunBusyAsync("Cleaning documents…", async ct =>
        {
            foreach (var r in rows)
            {
                ct.ThrowIfCancellationRequested();
                _live = r.Path;
                try
                {
                    var (changed, note) = await Task.Run(() => DocumentMetadata.Clean(r.Path), ct);
                    if (DocumentMetadata.Inspect(r.Path) is { } m) r.Meta = m;
                    r.Status = changed ? "✓ Cleaned" + (note is null ? "" : " - " + note) : note ?? "Nothing to remove";
                    r.IsChecked = false;
                    if (changed) ok++;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or System.Xml.XmlException)
                {
                    r.Status = "Error: " + ex.Message;
                    errors.Add($"{r.Name}: {ex.Message}");
                }
                done++;
            }
            UpdateDocSummary();
            StatusText = $"Cleaned {ok:N0} of {rows.Count:N0} files.";
            LiveLog.Done(StatusText);
        }, () => _live, () => (double)done / rows.Count);
        OnPropertyChanged(nameof(SelectedDoc));
        if (errors.Count > 0) Dialogs.Info("Could not edit (read-only, open in another program or damaged):\n\n" + Dialogs.List(errors));
    }

    private void ShowOnMap()
    {
        if (Selected?.Info is not { Latitude: { } la, Longitude: { } lo }) return;
        var url = string.Create(CultureInfo.InvariantCulture, $"https://www.openstreetmap.org/?mlat={la:0.000000}&mlon={lo:0.000000}#map=16/{la:0.000000}/{lo:0.000000}");
        Dialogs.Open(url);
    }
}
