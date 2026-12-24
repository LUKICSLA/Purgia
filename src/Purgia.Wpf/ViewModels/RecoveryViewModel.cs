using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using Purgia.Core.Recovery;
using Purgia.Core.SystemTools;
using Purgia.Core.Util;
using Purgia.Wpf.Mvvm;
using Purgia.Wpf.Services;

namespace Purgia.Wpf.ViewModels;

public sealed partial class RecoveryViewModel : PageViewModel
{
    private static readonly HashSet<string> PreviewImageExts = new(StringComparer.OrdinalIgnoreCase)
        { "jpg", "jpeg", "png", "gif", "bmp", "tif", "tiff", "ico", "webp", "heic", "heif", "avif" };

    private RecoveryVolume? _volume;
    private string _sourceInfo = "";
    private string? _scannedSource;
    private bool _sourceIsImage;
    private List<DeletedFile> _mftFiles = new();
    private string _drive = "";
    private bool _keepFolders = true;
    private bool _repairDamaged = true;
    private string _summary = "Select a drive (or a disk image) and start searching for deleted files.";
    private string _selectionText = "";
    private readonly RecoveryProgress _progress = new();
    private readonly DeepScanProgress _deepProgress = new();
    private readonly ImageProgress _imageProgress = new();
    private string _phase = "mft";

    private RecoveryRowVm? _selectedRow;
    private CancellationTokenSource? _previewCts;
    private ImageSource? _previewImage;
    private string? _previewText;
    private string? _previewMessage;
    private string _previewInfo = "";

    public RecoveryViewModel()
    {
        // NTFS, FAT, exFAT and RAW removable drives
        Drives = new ObservableCollection<string>(LocalDrives.Get()
            .Where(d => !d.Ready || d.Format is "NTFS" or "FAT" or "FAT32" or "exFAT").Select(d => d.Letter));
        _drive = Drives.FirstOrDefault() ?? "C:";
        UpdateSourceInfo();

        View = CollectionViewSource.GetDefaultView(Rows);
        View.Filter = o => o is RecoveryRowVm r && Matches(r);
        ScanCommand = new AsyncCommand(() => ScanAsync(deep: false), () => IsIdle && Drive.Length >= 2);
        DeepScanCommand = new AsyncCommand(() => ScanAsync(deep: true), () => IsIdle && Drive.Length >= 2);
        OpenImageCommand = new RelayCommand(OpenImage, () => IsIdle);
        FindPartitionsCommand = new AsyncCommand(FindPartitionsAsync, () => IsIdle);
        SearchContentCommand = new AsyncCommand(SearchContentAsync, () => IsIdle && _volume is not null && ContentQuery.Trim().Length > 0);
        ThumbnailsCommand = new AsyncCommand(ExtractThumbnailsAsync, () => IsIdle);
        SaveSessionCommand = new RelayCommand(SaveSession, () => IsIdle && _volume is not null && Rows.Count > 0);
        OpenSessionCommand = new AsyncCommand(OpenSessionAsync, () => IsIdle);
        SaveImageCommand = new AsyncCommand(SaveImageAsync, () => IsIdle && RecoverySource.IsDrive(Drive));
        RecoverCommand = new AsyncCommand(RecoverAsync, () => IsIdle && Rows.Any(r => r.IsChecked));
        CheckVisibleCommand = new RelayCommand(() => { foreach (var r in View.Cast<RecoveryRowVm>()) r.SetCheckedSilently(true); UpdateSelection(); }, () => IsIdle && Rows.Count > 0);
        CheckNoneCommand = new RelayCommand(() => { foreach (var r in Rows) r.SetCheckedSilently(false); UpdateSelection(); }, () => IsIdle && Rows.Count > 0);
        VerifyCommand = new AsyncCommand(VerifyAsync, () => IsIdle && Rows.Any(r => r.IsChecked));
        WipeCommand = new AsyncCommand(WipeAsync, () => IsIdle && Rows.Any(r => r.IsChecked));
        ExportCommand = new RelayCommand(Export, () => IsIdle && Rows.Count > 0);
    }

    public override string Title => "File recovery";
    public override string Glyph => "\uE777"; // circular "restore" arrows

    public ObservableCollection<string> Drives { get; }
    public string Drive { get => _drive; set { if (SetProperty(ref _drive, value)) UpdateSourceInfo(); } }
    /// <summary>File system and size of the selected source</summary>
    public string SourceInfo { get => _sourceInfo; private set => SetProperty(ref _sourceInfo, value); }
    public IEnumerable<string> TypeOptions => RecoveryFilter.Types;
    public IEnumerable<string> DateOptions => RecoveryFilter.Dates;
    public string DateFilter { get => _filter.Date; set => SetFilter(_filter with { Date = value ?? RecoveryFilter.AnyTime }); }
    public BulkCollection<RecoveryRowVm> Rows { get; } = new();
    public ICollectionView View { get; }
    public string Summary { get => _summary; private set => SetProperty(ref _summary, value); }
    public string SelectionText { get => _selectionText; private set => SetProperty(ref _selectionText, value); }
    public bool IsElevated { get; } = Admin.IsElevated;
    public string SupportedDeepFormats { get; } = "Deep scan reads all free space and recognizes files by their content even when the file system has forgotten them: " +
                                                  string.Join(", ", CarveFormats.SupportedNames) + ".";

    public string FilterText { get => _filter.Text; set => SetFilter(_filter with { Text = value ?? "" }); }
    public string TypeFilter { get => _filter.Type; set => SetFilter(_filter with { Type = value ?? RecoveryFilter.AllFiles }); }
    public bool HideOverwritten { get => _filter.HideOverwritten; set => SetFilter(_filter with { HideOverwritten = value }); }
    public bool KeepFolders { get => _keepFolders; set => SetProperty(ref _keepFolders, value); }
    /// <summary>Damaged photos and documents also get a repaired copy</summary>
    public bool RepairDamaged { get => _repairDamaged; set => SetProperty(ref _repairDamaged, value); }

    public ICommand ScanCommand { get; }
    public ICommand DeepScanCommand { get; }
    public ICommand OpenImageCommand { get; }
    public ICommand FindPartitionsCommand { get; }
    public ICommand SearchContentCommand { get; }
    public ICommand ThumbnailsCommand { get; }
    public ICommand SaveSessionCommand { get; }
    public ICommand OpenSessionCommand { get; }

    /// <summary>Saves the results so a long scan does not have to be repeated</summary>
    private void SaveSession()
    {
        if (_volume is not { } vol) return;
        var name = $"Purgia scan {System.IO.Path.GetFileName(vol.Source.TrimEnd('\\', ':'))} {DateTime.Now:yyyy-MM-dd HHmm}{RecoverySessions.Extension}";
        if (Dialogs.SaveFile(name, $"Purgia scan (*{RecoverySessions.Extension})|*{RecoverySessions.Extension}") is not { } path) return;
        try
        {
            RecoverySessions.Save(path, vol, Rows.Select(r => r.File));
            StatusText = $"Scan saved: {path}";
            LiveLog.Done($"Scan saved · {Rows.Count:N0} files · {path}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Dialogs.Error(ex.Message); }
    }

    private async Task OpenSessionAsync()
    {
        if (Dialogs.OpenFile($"Purgia scan (*{RecoverySessions.Extension})|*{RecoverySessions.Extension}", "Open a saved scan") is not { } path) return;
        RecoverySession session;
        List<DeletedFile> files;
        try { (session, files) = RecoverySessions.Load(path); }
        catch (Exception ex) when (ex is IOException or InvalidDataException or System.Text.Json.JsonException) { Dialogs.Error("The scan cannot be read: " + ex.Message); return; }

        var source = session.Source;
        if (RecoverySource.NeedsAdmin(source) && !EnsureAdmin("Opening this scan reads the disk directly and")) return;
        await RunBusyAsync("Opening the saved scan…", async ct =>
        {
            var vol = await Task.Run(() => RecoveryVolume.Open(source), ct);
            if (RecoverySessions.Mismatch(vol, session) is { } why)
            {
                vol.Dispose();
                Dialogs.Error(why);
                return;
            }
            Rows.Clear();
            _contentHits = null;
            SelectedRow = null;
            _volume?.Dispose();
            if (!Drives.Contains(source)) Drives.Add(source);
            _drive = source;
            OnPropertyChanged(nameof(Drive));
            UpdateSourceInfo();
            _volume = vol;
            _scannedSource = source;
            _sourceIsImage = !RecoverySource.IsDrive(source);
            _mftFiles = files.Where(f => !f.IsCarved).ToList();
            Rows.ReplaceAll(files.OrderByDescending(f => f.ModifiedUtc).Select(f => new RecoveryRowVm(f, UpdateSelection)));
            Summary = $"Saved scan from {session.CreatedUtc.ToLocalTime():g}: {files.Count:N0} files on {source}. " +
                      "Files written to the drive since then may have overwritten some of them – “Check integrity” shows the current state.";
            Refilter();
            StatusText = "Scan opened.";
        });
    }

    /// <summary>Saves the previews Windows keeps of viewed photos and videos - also of deleted ones</summary>
    private async Task ExtractThumbnailsAsync()
    {
        var caches = ThumbCache.CacheFiles(ThumbCache.DefaultFolder);
        if (caches.Count == 0) { Dialogs.Info("No Windows thumbnail cache was found for this user."); return; }
        if (Dialogs.PickFolder(null, "Where to save the thumbnails") is not { } target) return;
        target = System.IO.Path.Combine(target, $"Purgia thumbnails {DateTime.Now:yyyy-MM-dd HHmm}");
        int saved = 0;
        await RunBusyAsync("Reading the thumbnail cache…", async ct =>
        {
            saved = await Task.Run(() => ThumbCache.ExtractAll(ThumbCache.DefaultFolder, target, new SyncProgress<string>(p => _contentStatus = p), ct), ct);
            StatusText = $"Saved {saved:N0} thumbnails.";
        }, () => _contentStatus);
        if (saved == 0) { Dialogs.Info("The thumbnail cache is empty."); return; }
        Dialogs.Info($"Saved {saved:N0} thumbnails to\n{target}\n\nWindows keeps previews of photos and videos you have seen in Explorer – also of files that were deleted long ago or overwritten. " +
                     "They are small (up to the largest preview size Windows made), but often the only trace of a lost photo.");
        Dialogs.OpenFolder(target);
    }
    public ICommand SaveImageCommand { get; }
    public ICommand RecoverCommand { get; }
    public ICommand CheckVisibleCommand { get; }
    public ICommand CheckNoneCommand { get; }
    public ICommand VerifyCommand { get; }
    public ICommand WipeCommand { get; }
    public ICommand ExportCommand { get; }

    private void UpdateSourceInfo()
    {
        if (_sourceLabels.TryGetValue(_drive, out var label)) { SourceInfo = label; return; }
        if (!RecoverySource.IsDrive(_drive)) { SourceInfo = "Disk image · " + System.IO.Path.GetFileName(_drive); return; }
        try
        {
            var d = new DriveInfo(_drive);
            SourceInfo = d.IsReady
                ? $"{d.DriveFormat} · {ByteSize.Format(d.TotalSize)} · {(d.DriveType == DriveType.Removable ? "removable" : "local disk")}"
                : "No readable file system (RAW) – use the deep scan";
        }
        catch { SourceInfo = ""; }
    }
}
