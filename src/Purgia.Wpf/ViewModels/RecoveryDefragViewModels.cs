using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Purgia.Core.Defrag;
using Purgia.Core.Recovery;
using Purgia.Core.SystemTools;
using Purgia.Core.Util;
using Purgia.Wpf.Mvvm;
using Purgia.Wpf.Services;

namespace Purgia.Wpf.ViewModels;

// ======================================================================== File recovery

public sealed class RecoveryRowVm : ObservableObject
{
    private bool _isChecked;
    private readonly Action _onChanged;

    public RecoveryRowVm(DeletedFile f, Action onChanged)
    {
        File = f;
        _onChanged = onChanged;
    }

    public DeletedFile File { get; }
    public string Name => File.Name;
    public string Folder => File.Folder;
    public bool IsCarved => File.IsCarved;
    public long Size => File.Size;
    public DateTime ModifiedUtc => File.ModifiedUtc;
    public string Extension => System.IO.Path.GetExtension(File.Name).TrimStart('.').ToLowerInvariant();

    public string ChanceKey => File.Chance switch
    {
        RecoveryChance.Excellent => "ok",
        RecoveryChance.Partial => "warn",
        RecoveryChance.Overwritten => "bad",
        _ => "unknown",
    };

    public string ChanceText => File.Chance switch
    {
        RecoveryChance.Excellent => "Excellent",
        RecoveryChance.Partial => $"Partial ({File.OverwrittenShare:P0} overwritten)",
        RecoveryChance.Overwritten => "Overwritten",
        _ => "Unsupported",
    };

    public bool CanRecover => File.Chance is RecoveryChance.Excellent or RecoveryChance.Partial;

    public bool IsChecked
    {
        get => _isChecked;
        set { if (SetProperty(ref _isChecked, value && CanRecover)) _onChanged(); }
    }

    public void SetCheckedSilently(bool v) { _isChecked = v && CanRecover; OnPropertyChanged(nameof(IsChecked)); }

    public int Fragments => File.Fragments;
    public string? Note => File.Note;

    public string IntegrityKey => File.Integrity switch
    {
        IntegrityState.Valid => "ok", IntegrityState.Damaged => "bad", IntegrityState.Unknown => "unknown", _ => "",
    };

    public string IntegrityText => File.Integrity switch
    {
        IntegrityState.Valid => "✓ Valid", IntegrityState.Damaged => "✗ Damaged", IntegrityState.Unknown => "– cannot verify", _ => "",
    };

    /// <summary>Refresh after chance/integrity changed</summary>
    public void Refresh()
    {
        foreach (var p in new[] { nameof(ChanceKey), nameof(ChanceText), nameof(CanRecover), nameof(IntegrityKey), nameof(IntegrityText) })
            OnPropertyChanged(p);
        if (!CanRecover && _isChecked) { _isChecked = false; OnPropertyChanged(nameof(IsChecked)); }
    }
}

public sealed class RecoveryViewModel : PageViewModel
{
    private static readonly Dictionary<string, string[]> TypeFilters = new()
    {
        ["All files"] = Array.Empty<string>(),
        ["Images"] = new[] { "jpg", "jpeg", "png", "gif", "bmp", "heic", "heif", "avif", "webp", "tif", "tiff", "raw", "cr2", "cr3", "nef", "arw", "dng", "psd" },
        ["Documents"] = new[] { "doc", "docx", "xls", "xlsx", "ppt", "pptx", "pdf", "txt", "odt", "ods", "odp", "rtf", "csv", "md", "epub" },
        ["Videos"] = new[] { "mp4", "mov", "avi", "mkv", "wmv", "m4v", "webm", "3gp" },
        ["Music"] = new[] { "mp3", "flac", "wav", "m4a", "ogg", "aac", "wma" },
        ["Archives"] = new[] { "zip", "rar", "7z", "tar", "gz", "iso" },
        ["E-mails"] = new[] { "pst", "ost", "eml", "msg" },
        ["Deep scan only"] = Array.Empty<string>(),
    };

    private static readonly HashSet<string> PreviewImageExts = new(StringComparer.OrdinalIgnoreCase)
        { "jpg", "jpeg", "png", "gif", "bmp", "tif", "tiff", "ico", "webp", "heic", "heif", "avif" };
    private static readonly HashSet<string> PreviewTextExts = new(StringComparer.OrdinalIgnoreCase)
        { "txt", "csv", "log", "md", "xml", "json", "ini", "cfg", "html", "htm", "css", "js", "ts", "cs", "py", "sql", "ps1", "bat", "yml", "yaml", "reg", "rtf", "sqf", "hpp", "cpp", "h" };

    private static readonly Dictionary<string, TimeSpan?> DateFilters = new()
    {
        ["Any time"] = null,
        ["Last 24 hours"] = TimeSpan.FromDays(1),
        ["Last 7 days"] = TimeSpan.FromDays(7),
        ["Last 30 days"] = TimeSpan.FromDays(30),
        ["Last year"] = TimeSpan.FromDays(365),
    };

    private RecoveryVolume? _volume;
    private string _dateFilter = "Any time";
    private string _sourceInfo = "";
    private string? _scannedSource;
    private bool _sourceIsImage;
    private List<DeletedFile> _mftFiles = new();
    private string _drive = "";
    private string _filterText = "";
    private string _typeFilter = "All files";
    private bool _hideOverwritten = true;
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
        SaveImageCommand = new AsyncCommand(SaveImageAsync, () => IsIdle && IsDrive(Drive));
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
    public IEnumerable<string> TypeOptions => TypeFilters.Keys;
    public IEnumerable<string> DateOptions => DateFilters.Keys;
    public string DateFilter { get => _dateFilter; set { if (SetProperty(ref _dateFilter, value)) Refilter(); } }
    public BulkCollection<RecoveryRowVm> Rows { get; } = new();
    public ICollectionView View { get; }
    public string Summary { get => _summary; private set => SetProperty(ref _summary, value); }
    public string SelectionText { get => _selectionText; private set => SetProperty(ref _selectionText, value); }
    public bool IsElevated { get; } = Admin.IsElevated;
    public string SupportedDeepFormats { get; } = "Deep scan reads all free space and recognizes files by their content even when the file system has forgotten them: " +
                                                  string.Join(", ", CarveFormats.SupportedNames) + ".";

    public string FilterText { get => _filterText; set { if (SetProperty(ref _filterText, value)) Refilter(); } }
    public string TypeFilter { get => _typeFilter; set { if (SetProperty(ref _typeFilter, value)) Refilter(); } }
    public bool HideOverwritten { get => _hideOverwritten; set { if (SetProperty(ref _hideOverwritten, value)) Refilter(); } }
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
        bool needsAdmin = IsDrive(source) || source.StartsWith(@"\\.\");
        if (needsAdmin && !Admin.IsElevated)
        {
            if (Dialogs.Confirm("Opening this scan reads the disk directly and needs administrator rights.\n\nRestart Purgia as administrator?"))
                if (Admin.RestartElevated()) Application.Current.Shutdown();
            return;
        }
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
            _sourceIsImage = !IsDrive(source);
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
            saved = await Task.Run(() => ThumbCache.ExtractAll(ThumbCache.DefaultFolder, target, new SyncStringProgress(p => _contentStatus = p), ct), ct);
            StatusText = $"Saved {saved:N0} thumbnails.";
        }, () => _contentStatus);
        if (saved == 0) { Dialogs.Info("The thumbnail cache is empty."); return; }
        Dialogs.Info($"Saved {saved:N0} thumbnails to\n{target}\n\nWindows keeps previews of photos and videos you have seen in Explorer – also of files that were deleted long ago or overwritten. " +
                     "They are small (up to the largest preview size Windows made), but often the only trace of a lost photo.");
        Dialogs.OpenFolder(target);
    }

    private sealed class SyncStringProgress(Action<string> report) : IProgress<string>
    {
        public void Report(string value) => report(value);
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
        if (!IsDrive(_drive)) { SourceInfo = "Disk image · " + System.IO.Path.GetFileName(_drive); return; }
        try
        {
            var d = new DriveInfo(_drive);
            SourceInfo = d.IsReady
                ? $"{d.DriveFormat} · {ByteSize.Format(d.TotalSize)} · {(d.DriveType == DriveType.Removable ? "removable" : "local disk")}"
                : "No readable file system (RAW) – use the deep scan";
        }
        catch { SourceInfo = ""; }
    }

    // ------------------------------------------------------------------ preview

    public RecoveryRowVm? SelectedRow
    {
        get => _selectedRow;
        set { if (SetProperty(ref _selectedRow, value)) _ = LoadPreviewAsync(value); }
    }

    public ImageSource? PreviewImage { get => _previewImage; private set => SetProperty(ref _previewImage, value); }
    public string? PreviewText { get => _previewText; private set => SetProperty(ref _previewText, value); }
    public string? PreviewMessage { get => _previewMessage; private set => SetProperty(ref _previewMessage, value); }
    public string PreviewInfo { get => _previewInfo; private set => SetProperty(ref _previewInfo, value); }

    private async Task LoadPreviewAsync(RecoveryRowVm? row)
    {
        _previewCts?.Cancel();
        var cts = _previewCts = new CancellationTokenSource();
        PreviewImage = null;
        PreviewText = null;
        PreviewMessage = null;
        PreviewInfo = "";
        if (row is null) { PreviewMessage = "Select a file to see its preview."; return; }

        var f = row.File;
        PreviewInfo = string.Join("\n", new[]
        {
            f.IsCarved ? $"Type: {f.Kind} (found by deep scan)" : $"Path: {f.FullPath}",
            $"Size: {ByteSize.Format(f.Size)} ({f.Size:N0} B)",
            f.ModifiedUtc > DateTime.MinValue.AddDays(1) ? $"Modified: {f.ModifiedUtc.ToLocalTime():d MMM yyyy HH:mm}" : null,
            $"Chance: {row.ChanceText}",
            f.IsResident ? "Stored directly in the MFT record" : f.Fragments > 0 ? $"Fragments: {f.Fragments:N0} · first cluster {f.FirstCluster:N0}" : null,
            f.Note is null ? null : "Layout: " + f.Note,
        }.Where(x => x is not null));

        var vol = _volume;
        if (vol is null) return;
        if (f.Chance is RecoveryChance.Overwritten or RecoveryChance.Unsupported)
        {
            PreviewMessage = f.Chance == RecoveryChance.Overwritten
                ? "No preview – another file has already overwritten the content."
                : "No preview – the file is compressed or encrypted by NTFS.";
            return;
        }

        var ext = row.Extension;
        bool image = PreviewImageExts.Contains(ext) && f.Size <= 48L << 20;
        int max = image ? (int)f.Size : 64 * 1024;
        PreviewMessage = "Loading preview…";
        try
        {
            var result = await Task.Run(() =>
            {
                var data = vol.ReadContent(f, max);
                if (cts.IsCancellationRequested) return default;
                if (image)
                {
                    try
                    {
                        var bi = new BitmapImage();
                        bi.BeginInit();
                        bi.CacheOption = BitmapCacheOption.OnLoad;
                        bi.DecodePixelWidth = 640;
                        bi.StreamSource = new MemoryStream(data);
                        bi.EndInit();
                        bi.Freeze();
                        return (Image: (ImageSource?)bi, Text: (string?)null, Message: (string?)null);
                    }
                    catch
                    {
                        return (null, HexDump(data, 512), "The image cannot be decoded – its data may be damaged or the format needs a codec. First bytes:");
                    }
                }
                if (PreviewTextExts.Contains(ext) || LooksLikeText(data))
                    return (null, DecodeText(data), null);
                return (null, HexDump(data, 1024), "Binary file – first bytes:");
            }, cts.Token);
            if (cts.IsCancellationRequested) return;
            PreviewImage = result.Image;
            PreviewText = result.Text;
            PreviewMessage = result.Message;

            // structure check of the whole file (quick for most files)
            if (f.Integrity == IntegrityState.NotChecked && CarveFormats.CanVerify(ext) && f.Size <= 256L << 20)
            {
                await Task.Run(() => vol.CheckIntegrity(f), cts.Token);
                row.Refresh();
            }
            if (!cts.IsCancellationRequested && f.Integrity is IntegrityState.Valid or IntegrityState.Damaged)
                PreviewInfo += f.Integrity == IntegrityState.Valid
                    ? "\nStructure: ✓ complete and consistent"
                    : "\nStructure: ✗ damaged – the file will probably not open correctly";
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (!cts.IsCancellationRequested) PreviewMessage = "Preview failed: " + ex.Message;
        }
    }

    private static bool LooksLikeText(byte[] data)
    {
        if (data.Length == 0) return false;
        if (data.Length >= 2 && ((data[0] == 0xFF && data[1] == 0xFE) || (data[0] == 0xFE && data[1] == 0xFF))) return true;
        int n = Math.Min(data.Length, 4096), bad = 0;
        for (int i = 0; i < n; i++)
        {
            byte b = data[i];
            if (b == 0) return false;
            if (b < 0x09 || (b > 0x0D && b < 0x20)) bad++;
        }
        return bad * 20 < n;
    }

    private static string DecodeText(byte[] data)
    {
        string text;
        if (data.Length >= 2 && data[0] == 0xFF && data[1] == 0xFE) text = System.Text.Encoding.Unicode.GetString(data, 2, data.Length - 2);
        else if (data.Length >= 2 && data[0] == 0xFE && data[1] == 0xFF) text = System.Text.Encoding.BigEndianUnicode.GetString(data, 2, data.Length - 2);
        else text = System.Text.Encoding.UTF8.GetString(data);
        return text.Length > 20_000 ? text[..20_000] + "\n…" : text;
    }

    private static string HexDump(byte[] data, int max)
    {
        var sb = new System.Text.StringBuilder();
        int n = Math.Min(max, data.Length);
        for (int off = 0; off < n; off += 16)
        {
            sb.Append(off.ToString("X6")).Append("  ");
            for (int i = 0; i < 16; i++) sb.Append(off + i < n ? data[off + i].ToString("X2") + " " : "   ");
            sb.Append(' ');
            for (int i = 0; i < 16 && off + i < n; i++) { byte b = data[off + i]; sb.Append(b is >= 0x20 and < 0x7F ? (char)b : '.'); }
            sb.Append('\n');
        }
        return sb.ToString();
    }

    // ------------------------------------------------------------------ filtering

    private bool Matches(RecoveryRowVm r)
    {
        if (_hideOverwritten && !r.CanRecover) return false;
        if (_contentHits is not null && !_contentHits.Contains(r)) return false;
        if (_typeFilter == "Deep scan only" && !r.File.IsCarved) return false;
        if (DateFilters.TryGetValue(_dateFilter, out var age) && age is { } a &&
            (r.ModifiedUtc <= DateTime.MinValue.AddDays(1) || r.ModifiedUtc < DateTime.UtcNow - a)) return false;
        if (TypeFilters.TryGetValue(_typeFilter, out var exts) && exts.Length > 0 && !exts.Contains(r.Extension)) return false;
        if (!string.IsNullOrWhiteSpace(_filterText) &&
            !r.Name.Contains(_filterText, StringComparison.CurrentCultureIgnoreCase) &&
            !r.Folder.Contains(_filterText, StringComparison.CurrentCultureIgnoreCase)) return false;
        return true;
    }

    private HashSet<RecoveryRowVm>? _contentHits;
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
        var rows = View.Cast<RecoveryRowVm>().Where(r => r.CanRecover && r.Size is > 0 and <= ContentSearch.MaxBytes).ToList();
        var hits = new HashSet<RecoveryRowVm>();
        long bytes = rows.Sum(r => r.Size), read = 0;
        await RunBusyAsync($"Searching the content of {rows.Count:N0} files…", async ct =>
        {
            await Task.Run(() =>
            {
                int i = 0;
                foreach (var r in rows)
                {
                    ct.ThrowIfCancellationRequested();
                    _contentStatus = $"{++i:N0} / {rows.Count:N0} · {r.Name}";
                    try
                    {
                        if (ContentSearch.Contains(vol.ReadContent(r.File, (int)r.Size), query)) hits.Add(r);
                    }
                    catch (Exception ex) when (ex is IOException or InvalidDataException) { }
                    read += r.Size;
                }
            }, ct);
            StatusText = $"“{query}” found in {hits.Count:N0} of {rows.Count:N0} files.";
            LiveLog.Done(StatusText);
        }, () => _contentStatus, () => Share(read, bytes));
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

    // ------------------------------------------------------------------ scanning

    private static bool IsDrive(string source) => source.Length == 2 && source[1] == ':';

    private readonly Dictionary<string, string> _sourceLabels = new();
    private volatile string _partitionStatus = "";

    /// <summary>Lost or deleted partitions on the physical disks (or inside the selected image) become sources</summary>
    private async Task FindPartitionsAsync()
    {
        var (imagePath, _) = RecoveryVolume.ParseSource(Drive);
        bool image = !IsDrive(Drive) && !imagePath.StartsWith(@"\\.\") && File.Exists(imagePath);
        if (!image && !Admin.IsElevated)
        {
            if (Dialogs.Confirm("Searching the physical disks for lost partitions needs administrator rights.\n\nRestart Purgia as administrator?"))
                if (Admin.RestartElevated()) Application.Current.Shutdown();
            return;
        }
        var found = new List<(FoundPartition Partition, string Disk)>();
        double searched = 0, toSearch = 0;
        await RunBusyAsync("Searching for lost partitions…", async ct =>
        {
            var targets = new List<(string Path, string Name, long Size)>();
            if (image) targets.Add((imagePath, System.IO.Path.GetFileName(imagePath), new FileInfo(imagePath).Length));
            else foreach (var d in await PartitionFinder.ListDisksAsync(ct)) targets.Add((d.Path, $"Disk {d.Number} ({d.Name})", d.Size));
            toSearch = targets.Sum(t => (double)t.Size);
            double before = 0;
            foreach (var (path, name, size) in targets)
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    var parts = await Task.Run(() => PartitionFinder.Scan(path, new PctProgress(p =>
                    {
                        _partitionStatus = $"{name} · {p:P0}";
                        searched = before + p * size;
                    }), ct), ct);
                    found.AddRange(parts.Select(p => (p, name)));
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
                {
                    LiveLog.Warn($"{name}: {ex.Message}");
                }
                searched = before += size;
            }
            StatusText = $"Partitions found: {found.Count}, lost: {found.Count(f => !f.Partition.InTable)}";
        }, () => _partitionStatus, () => Share(searched, toSearch));

        var lost = found.Where(f => !f.Partition.InTable).ToList();
        foreach (var (p, disk) in lost)
        {
            _sourceLabels[p.Source] = $"Lost {p.FileSystem} partition · {disk} · at {ByteSize.Format(p.Offset)} · {ByteSize.Format(p.Size)}";
            if (!Drives.Contains(p.Source)) Drives.Add(p.Source);
        }
        if (lost.Count == 0)
        {
            Dialogs.Info(found.Count == 0
                ? "No file systems were found."
                : $"Found {found.Count} partitions, all of them are in the partition table – nothing is lost.\n\nIf a partition was formatted, scan it normally or run the deep scan.");
            return;
        }
        Dialogs.Info($"Found {lost.Count} lost or deleted {(lost.Count == 1 ? "partition" : "partitions")}:\n\n" +
                     string.Join("\n", lost.Select(l => _sourceLabels[l.Partition.Source])) +
                     "\n\nThey were added to the source list – the first one is selected. Run “Search for deleted files” to see its files; recover them to another disk.");
        Drive = lost[0].Partition.Source;
    }

    private static double? Share(double done, double total) => total > 0 ? Math.Min(1, done / total) : null;

    private sealed class PctProgress(Action<double> report) : IProgress<double>
    {
        public void Report(double value) => report(value);
    }

    private void OpenImage()
    {
        var path = Dialogs.OpenFile("Disk images (*.img;*.dd;*.raw;*.bin;*.ima)|*.img;*.dd;*.raw;*.bin;*.ima|All files|*.*",
            "Open an NTFS disk image");
        if (path is null) return;
        if (!Drives.Contains(path)) Drives.Add(path);
        Drive = path;
    }

    private async Task ScanAsync(bool deep)
    {
        var source = Drive;
        bool isImage = !IsDrive(source);
        if ((!isImage || source.StartsWith(@"\\.\")) && !Admin.IsElevated)
        {
            if (Dialogs.Confirm("Searching for deleted files reads the disk directly and needs administrator rights.\n\nRestart Purgia as administrator?"))
                if (Admin.RestartElevated()) Application.Current.Shutdown();
            return;
        }

        bool reuse = deep && _volume is not null && _scannedSource == source;
        string label = isImage ? System.IO.Path.GetFileName(source) : source;
        if (!reuse)
        {
            Rows.Clear();
            _contentHits = null;
            SelectedRow = null;
            _volume?.Dispose();
            _volume = null;
            _mftFiles = new();
        }
        else
        {
            Rows.RemoveAll(Rows.Where(r => r.File.IsCarved).ToHashSet());
        }
        _progress.RecordsDone = 0; _progress.RecordsTotal = 0; _progress.Found = 0;
        _deepProgress.ClustersDone = 0; _deepProgress.ClustersTotal = 0; _deepProgress.Found = 0; _deepProgress.Files.Clear();

        await RunBusyAsync(deep ? $"Deep scan of {label}…" : $"Searching for deleted files on {label}…", async ct =>
        {
            if (!reuse)
            {
                _phase = "mft";
                var vol = await Task.Run(() => RecoveryVolume.Open(source), ct);
                if (!vol.SupportsQuickScan && !deep)
                {
                    _volume = vol;
                    _scannedSource = source;
                    _sourceIsImage = isImage;
                    Summary = $"{label}: the file system is unknown or damaged (RAW), so file names cannot be read. " +
                              "Run the deep scan – it finds photos, documents, videos and archives by their content.";
                    StatusText = "Use the deep scan.";
                    return;
                }
                List<DeletedFile> files;
                try
                {
                    files = await Task.Run(() =>
                    {
                        var list = vol.Scan(_progress, ct);
                        int renamed = vol.ApplyRecycleBinNames(list);
                        if (renamed > 0) LiveLog.Done($"Recycle Bin: original names restored for {renamed:N0} files");
                        return list;
                    }, ct);
                }
                catch
                {
                    vol.Dispose(); // an open drive cannot be ejected
                    throw;
                }
                _volume = vol;
                _scannedSource = source;
                _sourceIsImage = isImage;
                _mftFiles = files;
                Rows.ReplaceAll(files.OrderByDescending(f => f.ModifiedUtc).Select(f => new RecoveryRowVm(f, UpdateSelection)));
            }

            int carvedCount = 0;
            if (deep && _volume is { } v)
            {
                _phase = "deep";
                var known = _mftFiles;
                List<DeletedFile> carved;
                try { carved = await Task.Run(() => v.DeepScan(_deepProgress, ct, known), ct); }
                catch (Exception) when (_deepProgress.Files.Count > 0)
                {
                    // cancelled or the drive went away: what hours of searching found stays in the list
                    Rows.AddRange(_deepProgress.Files.Select(f => new RecoveryRowVm(f, UpdateSelection)));
                    Summary = $"The deep scan did not finish. It found {_deepProgress.Files.Count:N0} files until then, they are in the list and can be recovered.";
                    Refilter();
                    throw;
                }
                carvedCount = carved.Count;
                Rows.AddRange(carved.Select(f => new RecoveryRowVm(f, UpdateSelection)));
            }

            int good = _mftFiles.Count(f => f.Chance == RecoveryChance.Excellent);
            string fs = _volume?.FileSystem ?? "";
            Summary = $"{fs}: found {_mftFiles.Count:N0} deleted files on {label} – {good:N0} with an excellent chance of recovery." +
                      (deep ? $" Deep scan found another {carvedCount:N0} files in free space (original names are unknown)." :
                              " Missing a file? Try the deep scan.");
            if (IsDrive(source) && Purgia.Core.Defrag.Defragmenter.IsSsd(source) == true)
                Summary += " This is an SSD: Windows tells it to erase deleted data (TRIM), often within minutes, so older files may contain only zeros – " +
                           "“Check integrity” shows which still have content. Previous versions, Deletion history and the thumbnail cache can still help.";
            Refilter();
            StatusText = deep ? "Deep scan finished." : "Search finished.";
        },
        () => _phase == "deep"
            ? $"Free space {(double)_deepProgress.ClustersDone / Math.Max(1, _deepProgress.ClustersTotal):P0} · found {_deepProgress.Found:N0}"
            : $"MFT {_progress.RecordsDone:N0} / {_progress.RecordsTotal:N0} · found {_progress.Found:N0}",
        () => _phase == "deep"
            ? _deepProgress.ClustersTotal > 0 ? (double)_deepProgress.ClustersDone / _deepProgress.ClustersTotal : null
            : _progress.RecordsTotal > 0 ? (double)_progress.RecordsDone / _progress.RecordsTotal : null);
    }

    // ------------------------------------------------------------------ drive image

    private async Task SaveImageAsync()
    {
        var drive = Drive;
        if (!IsDrive(drive)) return;
        if (!Admin.IsElevated)
        {
            if (Dialogs.Confirm("Creating a drive image reads the disk directly and needs administrator rights.\n\nRestart Purgia as administrator?"))
                if (Admin.RestartElevated()) Application.Current.Shutdown();
            return;
        }
        var target = Dialogs.SaveFile($"{drive[0]}-drive-{DateTime.Now:yyyy-MM-dd}.img", "Disk image (*.img)|*.img");
        if (target is null) return;
        var targetRoot = System.IO.Path.GetPathRoot(System.IO.Path.GetFullPath(target)) ?? "";
        if (targetRoot.StartsWith(drive, StringComparison.OrdinalIgnoreCase))
        {
            Dialogs.Error($"The image must be saved to another drive than {drive} – it is as large as the whole drive and would overwrite the deleted files.");
            return;
        }
        _phase = "image";
        bool done = false;
        await RunBusyAsync($"Saving an image of {drive}…", async ct =>
        {
            using var vol = await Task.Run(() => RecoveryVolume.Open(drive), ct);
            long size = vol.ImageLength;
            var old = new FileInfo(target);
            long free = new DriveInfo(targetRoot).AvailableFreeSpace + (old.Exists ? old.Length : 0);
            if (free < size)
                throw new IOException($"Not enough space on {targetRoot}: the image needs {ByteSize.Format(size)}, free is {ByteSize.Format(free)}.");
            if (old.Exists) old.Delete(); // only now: the drive could be opened and there is room, an older image may be the only copy
            try { await Task.Run(() => vol.CreateImage(target, _imageProgress, ct), ct); }
            catch { try { System.IO.File.Delete(target); } catch { } throw; }
            done = true;
            StatusText = $"Image saved: {target}";
        },
        () => $"{ByteSize.Format(_imageProgress.BytesDone)} / {ByteSize.Format(_imageProgress.BytesTotal)}" +
              (_imageProgress.BadSectors > 0 ? $" · {_imageProgress.BadSectors:N0} unreadable sectors" : ""),
        () => _imageProgress.BytesTotal > 0 ? (double)_imageProgress.BytesDone / _imageProgress.BytesTotal : null);

        if (done && Dialogs.Confirm($"The image of {drive} was saved to:\n{target}" +
                                     (_imageProgress.BadSectors > 0 ? $"\n\n{_imageProgress.BadSectors:N0} unreadable sectors were filled with zeros." : "") +
                                     "\n\nSearch for deleted files in the image now? Working with the image does not touch the drive at all."))
        {
            if (!Drives.Contains(target)) Drives.Add(target);
            Drive = target;
            await ScanAsync(deep: false);
        }
    }

    // ------------------------------------------------------------------ recovery

    private async Task RecoverAsync()
    {
        var rows = Rows.Where(r => r.IsChecked).ToList();
        if (_volume is null || _scannedSource is null || rows.Count == 0) return;
        var target = Dialogs.PickFolder(null, "Where to save recovered files (preferably another drive!)");
        if (target is null) return;

        var realTarget = Purgia.Core.IO.PathSafety.FinalPath(target) ?? System.IO.Path.GetFullPath(target);
        bool sameDrive = RecoveryTarget.IsOnSource(_scannedSource, realTarget, IsDrive(_scannedSource) ? null : Purgia.Core.DiskTest.DiskInventory.DisksOf(realTarget));
        string sourceName = IsDrive(_scannedSource) ? _scannedSource : "the disk with the lost partition";
        long total = rows.Sum(r => r.Size);
        // same drive: buffer everything first so files can't overwrite each other
        long memoryBudget = Math.Min(2L << 30, GC.GetGCMemoryInfo().TotalAvailableMemoryBytes / 3);
        bool buffered = sameDrive && total <= memoryBudget && rows.All(r => r.Size < int.MaxValue);
        if (sameDrive)
        {
            var msg = $"The target folder is on the same drive ({sourceName}) you are recovering from.\n\n" +
                      "Every recovered file is written into free space of this drive, so it can permanently overwrite other deleted files " +
                      "you may still want. Recovering to another drive or a USB stick is always safer.\n\n" +
                      (buffered
                          ? "Purgia will first read all selected files into memory and only then write them, so they cannot damage each other."
                          : $"The selection ({ByteSize.Format(total)}) is too large to buffer in memory – later files may be damaged by earlier ones. Consider recovering in smaller batches.") +
                      $"\n\nRecover to {sourceName} anyway?";
            if (!Dialogs.Confirm(msg, "Purgia – recover to the same drive?")) return;
        }

        int ok = 0, fail = 0, repaired = 0, incomplete = 0;
        long processed = 0;
        var errors = new List<string>();
        var vol = _volume;
        bool keepFolders = KeepFolders, repair = RepairDamaged;
        await RunBusyAsync("Recovering files…", async ct =>
        {
            await Task.Run(() =>
            {
                var buffers = new Dictionary<RecoveryRowVm, byte[]>();
                if (buffered)
                {
                    foreach (var r in rows)
                    {
                        ct.ThrowIfCancellationRequested();
                        try { buffers[r] = vol.ReadContent(r.File, (int)r.Size); }
                        catch (Exception ex) when (ex is not OperationCanceledException) { LiveLog.Warn($"Could not read · {r.Name}: {ex.Message}"); }
                        processed += r.Size;
                    }
                    LiveLog.Info($"Read {buffers.Count:N0} files ({ByteSize.Format(buffers.Values.Sum(b => (long)b.Length))}) into memory – writing");
                }

                foreach (var r in rows)
                {
                    ct.ThrowIfCancellationRequested();
                    try
                    {
                        var folder = keepFolders
                            ? RecoveryTarget.FolderFor(target, r.Folder)
                            : target;
                        Directory.CreateDirectory(folder);
                        var path = UniquePath(System.IO.Path.Combine(folder, RecoveryTarget.SafeName(r.Name)));
                        long missing;
                        if (buffered)
                        {
                            if (!buffers.TryGetValue(r, out var data)) throw new IOException("the file could not be read");
                            if (data.Length == 0 && r.Size > 0) throw new IOException("nothing of the content can be read");
                            using (var fs = new FileStream(path, FileMode.CreateNew, FileAccess.Write)) fs.Write(data);
                            missing = r.Size - data.Length;
                        }
                        else missing = vol.Recover(r.File, path, ct);
                        if (missing > 0)
                        {
                            incomplete++;
                            LiveLog.Warn($"Incomplete · {r.Name}: the last {ByteSize.Format(missing)} could not be found");
                        }
                        if (r.File.ModifiedUtc > DateTime.MinValue.AddDays(1))
                            try { System.IO.File.SetLastWriteTimeUtc(path, r.File.ModifiedUtc); } catch { }
                        LiveLog.Done($"Recovered · {r.File.FullPath} → {path}");
                        ActivityStore.Count(ActivityCounter.FilesRecovered);
                        ok++;
                        if (repair && r.File.Integrity != IntegrityState.Valid && FileRepair.CanRepair(System.IO.Path.GetExtension(path)))
                        {
                            try
                            {
                                if (FileRepair.TryRepairFile(path) is { } fixedFile)
                                {
                                    repaired++;
                                    LiveLog.Done($"Repaired · {fixedFile.Message} → {fixedFile.Path}");
                                }
                            }
                            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { LiveLog.Warn($"Repair failed · {r.Name}: {ex.Message}"); }
                        }
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        fail++;
                        errors.Add($"{r.Name}: {ex.Message}");
                        LiveLog.Warn($"Could not recover · {r.Name}: {ex.Message}");
                    }
                    processed += r.Size;
                }
            }, ct);
            StatusText = $"Recovered: {ok}" + (incomplete > 0 ? $", incomplete: {incomplete}" : "") + (fail > 0 ? $", failed: {fail}" : "");
        }, progressProbe: () => Share(processed, buffered ? 2 * total : total)); // buffered: read, then written

        var report = $"Recovered files: {ok}\nSaved to: {target}";
        if (incomplete > 0)
            report += $"\n\n{incomplete} {(incomplete == 1 ? "file is" : "files are")} incomplete – the end of the content could not be found on the disk. The live log names them.";
        if (repaired > 0)
            report += $"\n\n{repaired} damaged {(repaired == 1 ? "file was" : "files were")} repaired – the repaired copy is saved next to the original as “… (repaired)”.";
        if (rows.Any(r => r.File.Chance == RecoveryChance.Partial))
            report += "\n\nFiles with a partial chance may be damaged (another file overwrote part of the content).";
        if (rows.Any(r => r.File.IsCarved))
            report += "\n\nFiles from the deep scan have generated names – rename them after checking the content.";
        if (errors.Count > 0) report += "\n\n" + string.Join("\n", errors.Take(10));
        Dialogs.Info(report);
        if (ok > 0) Dialogs.OpenFolder(target);
    }

    // ------------------------------------------------------------------ integrity, wipe, export

    private async Task VerifyAsync()
    {
        var rows = Rows.Where(r => r.IsChecked).ToList();
        if (_volume is not { } vol || rows.Count == 0) return;
        int valid = 0, damaged = 0, unknown = 0, i = 0;
        await RunBusyAsync("Checking file structure…", async ct =>
        {
            LiveLog.Section($"Structure check of {rows.Count:N0} files");
            foreach (var r in rows)
            {
                ct.ThrowIfCancellationRequested();
                i++;
                var state = await Task.Run(() => vol.CheckIntegrity(r.File), ct);
                r.Refresh();
                switch (state)
                {
                    case IntegrityState.Valid: valid++; break;
                    case IntegrityState.Damaged: damaged++; LiveLog.Warn($"Damaged · {r.File.FullPath}"); break;
                    default: unknown++; break;
                }
            }
            StatusText = $"Valid: {valid} · damaged: {damaged} · cannot verify: {unknown}";
            LiveLog.Done(StatusText);
        }, () => $"{i:N0} / {rows.Count:N0}", () => rows.Count > 0 ? (double)i / rows.Count : null);
    }

    private async Task WipeAsync()
    {
        if (_volume is not { } vol) return;
        if (vol.WipeUnavailableReason is { } why) { Dialogs.Info(why); return; }
        if (!Admin.IsElevated) { Dialogs.Info("Secure overwrite needs administrator rights – use “Run as administrator” at the bottom left."); return; }
        var all = Rows.Where(r => r.IsChecked).ToList();
        var rows = all.Where(r => !r.File.IsResident).ToList();
        if (rows.Count == 0)
        {
            Dialogs.Info("The checked files are so small that NTFS stores them inside their MFT records – their data cannot be overwritten this way.");
            return;
        }
        string ssd = Defragmenter.IsSsd(vol.Source) == true
            ? "\n\nThis is an SSD: Windows usually erases deleted data on SSDs by itself (TRIM), so the data may already be gone."
            : "";
        string skipped = all.Count > rows.Count ? $"\n\n{all.Count - rows.Count:N0} very small files stored inside the MFT will be skipped." : "";
        if (!Dialogs.Confirm($"Securely overwrite the remaining data of {rows.Count:N0} deleted files ({ByteSize.Format(rows.Sum(r => r.Size))})?\n\n" +
                             "Their content will be replaced with zeros and can NEVER be recovered – not by Purgia or any other tool. " +
                             "Only clusters that are still free are overwritten; existing files are not touched." + ssd + skipped, "Purgia – secure overwrite"))
            return;
        int ok = 0;
        long clusters = 0, bytes = rows.Sum(r => r.Size), processed = 0;
        var errors = new List<string>();
        await RunBusyAsync("Securely overwriting…", async ct =>
        {
            LiveLog.Section($"Secure overwrite of {rows.Count:N0} deleted files on {vol.Source}");
            foreach (var r in rows)
            {
                ct.ThrowIfCancellationRequested();
                try { clusters += await Task.Run(() => vol.Wipe(r.File, ct), ct); ok++; }
                catch (Exception ex) when (ex is not OperationCanceledException) { errors.Add($"{r.Name}: {ex.Message}"); LiveLog.Warn($"Not overwritten · {r.Name}: {ex.Message}"); }
                processed += r.Size;
                r.Refresh();
            }
            StatusText = $"Overwritten: {ok}" + (errors.Count > 0 ? $", failed: {errors.Count}" : "");
        }, progressProbe: () => Share(processed, bytes));
        Dialogs.Info($"Securely overwritten: {ok} of {rows.Count} files ({ByteSize.Format(clusters * vol.ClusterSize)})." +
                     (errors.Count > 0 ? "\n\nFailed:\n" + string.Join("\n", errors.Take(10)) + $"\n\nDetails are in the log: {Log.LogDirectory}" : ""));
        UpdateSelection();
    }

    private void Export()
    {
        var path = Dialogs.SaveFile($"deleted-files-{DateTime.Now:yyyy-MM-dd}.csv");
        if (path is null) return;
        static string Q(string? v) => "\"" + (v ?? "").Replace("\"", "\"\"") + "\"";
        var sb = new System.Text.StringBuilder("Name;Folder;Size;Modified;Chance;Integrity;Fragments;Note\r\n");
        foreach (var r in View.Cast<RecoveryRowVm>())
            sb.Append(Q(r.Name)).Append(';').Append(Q(r.Folder)).Append(';').Append(r.Size).Append(';')
              .Append(r.ModifiedUtc > DateTime.MinValue.AddDays(1) ? r.ModifiedUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm") : "").Append(';')
              .Append(Q(r.ChanceText)).Append(';').Append(Q(r.IntegrityText)).Append(';').Append(r.Fragments).Append(';').Append(Q(r.Note)).Append("\r\n");
        try
        {
            System.IO.File.WriteAllText(path, sb.ToString(), new System.Text.UTF8Encoding(true));
            StatusText = $"Exported {View.Cast<object>().Count():N0} rows · {path}";
        }
        catch (Exception ex) { Dialogs.Error($"Export failed: {ex.Message}"); }
    }

    private static string UniquePath(string path)
    {
        if (!System.IO.File.Exists(path)) return path;
        var dir = System.IO.Path.GetDirectoryName(path)!;
        var stem = System.IO.Path.GetFileNameWithoutExtension(path);
        var ext = System.IO.Path.GetExtension(path);
        for (int i = 2; ; i++)
        {
            var p = System.IO.Path.Combine(dir, $"{stem} ({i}){ext}");
            if (!System.IO.File.Exists(p)) return p;
        }
    }
}

// ======================================================================== Defragmentation

public sealed class FragRowVm : ObservableObject
{
    private bool _isChecked = true;
    private int _fragments;
    private string _state = "";

    public FragRowVm(FragmentedFile f) { File = f; _fragments = f.Fragments; }
    public FragmentedFile File { get; }
    public string Path => File.Path;
    public long Size => File.Size;
    public int Fragments { get => _fragments; set => SetProperty(ref _fragments, value); }
    public bool IsChecked { get => _isChecked; set => SetProperty(ref _isChecked, value); }
    public string State { get => _state; set => SetProperty(ref _state, value); }
}

public sealed class DefragViewModel : PageViewModel
{
    private string _drive;
    private string _mediaText = "";
    private bool? _isSsd;
    private double[] _mapCells = Array.Empty<double>();
    private bool[] _mapMarked = Array.Empty<bool>();
    private VolumeMap? _map;
    private string _mapText = "The disk map appears after loading (requires administrator rights).";
    private string _summary = "";
    private volatile string _live = "";

    public DefragViewModel()
    {
        Drives = new ObservableCollection<string>(ListDrives());
        _drive = Drives.FirstOrDefault(d => Environment.GetFolderPath(Environment.SpecialFolder.Windows).StartsWith(d, StringComparison.OrdinalIgnoreCase))
                 ?? Drives.FirstOrDefault() ?? "C:";

        LoadMapCommand = new AsyncCommand(LoadMapAsync, () => IsIdle);
        AnalyzeCommand = new AsyncCommand(() => AnalyzeAsync(null), () => IsIdle);
        AnalyzeFolderCommand = new AsyncCommand(AnalyzeFolderAsync, () => IsIdle);
        DefragSelectedCommand = new AsyncCommand(DefragSelectedAsync, () => IsIdle && Files.Any(f => f.IsChecked));
        // the Windows optimizer does not support exFAT - Purgia's own defragmentation does
        OptimizeDriveCommand = new AsyncCommand(() => RunDefragExeAsync("/O /U /V", "Drive optimization"), () => IsIdle && _format != "exFAT");
        AnalyzeDriveCommand = new AsyncCommand(() => RunDefragExeAsync("/A /U /V", "Drive analysis (Windows)"), () => IsIdle && _format != "exFAT");
        DefragDriveCommand = new AsyncCommand(DefragDriveAsync, () => IsIdle);
        LastScheduledText = (ScheduledDefrag.LastResult() ?? App.Settings.LastDefragText) is { } t ? "Last run by Purgia: " + t : "";
    }

    private bool _opened;
    private bool _scheduleEnabled;
    private bool _scheduleLoading = true;
    private int _modeIndex;

    public List<string> Modes { get; } = new()
    {
        "Quick - badly fragmented files",
        "Full - all files + free space",
        "Full + large files to the end",
        "Consolidate free space only",
        "Large files to the end only",
    };
    public int ModeIndex { get => _modeIndex; set => SetProperty(ref _modeIndex, value); }
    public ICommand DefragDriveCommand { get; }
    public string LastScheduledText { get; }

    /// <summary>Weekly quick defragmentation of HDDs while idle</summary>
    public bool ScheduleEnabled
    {
        get => _scheduleEnabled;
        set
        {
            if (_scheduleLoading || value == _scheduleEnabled) return;
            if (!EnsureAdmin("Scheduled defragmentation")) { OnPropertyChanged(); return; }
            try
            {
                if (value) ScheduledDefrag.Schedule();
                else ScheduledDefrag.Remove();
                SetProperty(ref _scheduleEnabled, value);
                StatusText = value ? ScheduledDefrag.RunsPurgia
                        ? "Weekly defragmentation of hard drives by Purgia scheduled (runs only while the PC is idle)."
                        : "Weekly defragmentation scheduled with the Windows optimizer. Purgia does it itself once it is installed in Program Files (Settings)." : "Scheduled defragmentation removed.";
            }
            catch (Exception ex)
            {
                Dialogs.Error(ex.Message);
                OnPropertyChanged();
            }
        }
    }

    private async Task LoadScheduleAsync()
    {
        bool outdated = false;
        bool exists = await Task.Run(() =>
        {
            try { ScheduledDefrag.Renew(); }
            catch (Exception ex) { Log.Write("ERROR scheduled defrag not renewed: " + ex.Message); }
            outdated = ScheduledDefrag.IsOutdated();
            return ScheduledDefrag.Exists();
        });
        if (outdated) StatusText = "The weekly defragmentation was scheduled by another version of Purgia. Open this page once as administrator to renew it.";
        _scheduleEnabled = exists;
        _scheduleLoading = false;
        OnPropertyChanged(nameof(ScheduleEnabled));
    }

    private async Task DefragDriveAsync()
    {
        int mode = ModeIndex;
        if (_isSsd == true)
        {
            Dialogs.Info("This is an SSD. Defragmentation does not help it and only wears it out – use “Optimize drive” (TRIM) instead.");
            return;
        }
        if (_isSsd is null &&
            !Dialogs.Confirm((_removable ? "This looks like a USB flash drive or a memory card." : "Purgia could not find out whether this is a hard drive or an SSD.") + " Flash memory is not slowed down by fragmentation and every rewrite wears it.\n\nDefragment anyway (e.g. it is a hard drive)?", "Defragment drive"))
            return;
        if (!EnsureAdmin("Drive defragmentation")) return;
        var what = mode switch
        {
            0 => "defragment badly fragmented files (5+ fragments, up to 1 GB)",
            1 => "defragment all fragmented files and then pack files towards the start of the drive to merge free space",
            2 => "defragment all fragmented files, move files over 1 GB (videos, disk images, game archives) to the end of the drive and pack the rest towards the start – the start, the fastest part of a hard drive, stays for files used often",
            3 => "pack files towards the start of the drive to merge free space",
            _ => "move files over 1 GB (videos, disk images, game archives) to the end of the drive",
        };
        if (!Dialogs.Confirm($"Purgia will {what} on {_drive}.\n\nIt may take a long time; the PC can be used meanwhile and the operation can be cancelled at any time. Files opened exclusively by running programs are skipped.\n\nContinue?", "Defragment drive"))
            return;

        DefragRunResult? result = null;
        int moved = 0;
        Files.Clear();
        await RunBusyAsync($"Defragmenting {_drive}…", async ct =>
        {
            var progress = new SyncProgress(p => _live = p);
            if (mode == 4)
            {
                moved = await Task.Run(() => Defragmenter.MoveLargeFilesToEnd(_drive, new DefragOptions().MaxConsolidateFileSize, progress, ct), ct);
                Summary = $"Moved {moved:N0} large files to the end of the drive";
            }
            else if (mode == 3)
            {
                var (bits, clusters) = await Task.Run(() => Defragmenter.ReadVolumeBitmap(_drive), ct);
                long before = Defragmenter.LargestFreeRun(bits, clusters);
                moved = await Task.Run(() => Defragmenter.ConsolidateFreeSpace(_drive, new DefragOptions().MaxConsolidateFileSize, progress, ct), ct);
                (bits, clusters) = await Task.Run(() => Defragmenter.ReadVolumeBitmap(_drive), ct);
                long after = Defragmenter.LargestFreeRun(bits, clusters);
                int cs = Defragmenter.GetClusterSize(_drive, clusters);
                Summary = $"Moved {moved:N0} files · largest free block {ByteSize.Format(before * cs)} → {ByteSize.Format(after * cs)}";
            }
            else
            {
                var options = mode switch { 0 => DefragOptions.Quick, 1 => DefragOptions.Full, _ => DefragOptions.Layout };
                result = await Task.Run(() => Defragmenter.DefragmentDrive(_drive, options, progress, ct), ct);
                Summary = $"Defragmented {result.Defragmented:N0} of {result.Candidates:N0} files · fragments {result.FragmentsBefore:N0} → {result.FragmentsAfter:N0}" +
                          (options.MoveLargeToEnd ? $" · {result.MovedToEnd:N0} large files to the end" : "") +
                          (options.ConsolidateFreeSpace ? $" · moved {result.MovedForFreeSpace:N0} files" : "") +
                          $" · largest free block {ByteSize.Format(result.LargestFreeBefore * result.ClusterSize)} → {ByteSize.Format(result.LargestFreeAfter * result.ClusterSize)}";
            }
            StatusText = "Defragmentation finished.";
        }, () => _live);

        if (result is { Failed: > 0 } r)
            Dialogs.Info($"Not moved: {r.Failed:N0} files.\n\n" + string.Join("\n", r.Errors.Take(8)) +
                         (r.Failed > 8 ? $"\n… and {r.Failed - 8:N0} more" : "") +
                         "\n\nFiles opened by running programs (with an exclusive lock) cannot be moved – close the program and try again.");
        if (_map is not null && LoadMapCommand.CanExecute(null)) LoadMapCommand.Execute(null);
    }

    public override string Title => "Defragmentation";
    public override string Glyph => "";

    public ObservableCollection<string> Drives { get; }

    private static List<string> ListDrives() => LocalDrives.Get()
        .Where(d => d.Ready && Defragmenter.IsSupportedFormat(d.Format)).Select(d => d.Letter).ToList();

    /// <summary>USB drives plugged in later appear without restarting Purgia</summary>
    public override void OnActivated()
    {
        if (!_opened)
        {
            _opened = true; // asks the disk and Task Scheduler - not while the window opens
            UpdateMedia();
            _ = LoadScheduleAsync();
        }
        if (IsBusy) return;
        var now = ListDrives();
        foreach (var d in Drives.Except(now).ToList()) if (d != _drive) Drives.Remove(d);
        foreach (var d in now.Except(Drives).ToList()) Drives.Add(d);
    }
    public string Drive
    {
        get => _drive;
        set
        {
            if (!SetProperty(ref _drive, value)) return;
            Files.Clear();
            MapCells = Array.Empty<double>();
            MapMarked = Array.Empty<bool>();
            Summary = "";
            UpdateMedia();
        }
    }

    public string MediaText { get => _mediaText; private set => SetProperty(ref _mediaText, value); }
    public bool IsSsd => _isSsd == true;
    public double[] MapCells { get => _mapCells; private set => SetProperty(ref _mapCells, value); }
    public bool[] MapMarked { get => _mapMarked; private set => SetProperty(ref _mapMarked, value); }
    public string MapText { get => _mapText; private set => SetProperty(ref _mapText, value); }
    public string Summary { get => _summary; private set => SetProperty(ref _summary, value); }
    public ObservableCollection<FragRowVm> Files { get; } = new();

    public ICommand LoadMapCommand { get; }
    public ICommand AnalyzeCommand { get; }
    public ICommand AnalyzeFolderCommand { get; }
    public ICommand DefragSelectedCommand { get; }
    public ICommand OptimizeDriveCommand { get; }
    public ICommand AnalyzeDriveCommand { get; }

    private string _format = "";
    private bool _removable;

    private void UpdateMedia()
    {
        _isSsd = Defragmenter.IsSsd(_drive);
        try
        {
            var d = new DriveInfo(_drive);
            _format = d.DriveFormat;
            _removable = d.DriveType == DriveType.Removable;
        }
        catch { _format = ""; _removable = false; }
        var media = _isSsd switch
        {
            true => "SSD – defragmentation is not needed and would only wear the drive. Use “Optimize drive” (TRIM).",
            false => "HDD – defragmentation speeds up loading of fragmented files.",
            _ when _removable => "USB flash drive or memory card – fragmentation hardly slows them down and every rewrite wears the flash; defragment only an external hard drive.",
            _ => "The drive type could not be determined.",
        };
        if (_format == "exFAT")
            media += " exFAT: the Windows optimizer does not support it, Purgia's own defragmentation does (drive, folder and selected files).";
        else if (_format is "FAT" or "FAT32")
            media += $" {_format}: Purgia defragments it the same way as NTFS.";
        MediaText = media;
        OnPropertyChanged(nameof(IsSsd));
        CommandManager.InvalidateRequerySuggested();
    }

    private bool EnsureAdmin(string what)
    {
        if (Admin.IsElevated) return true;
        if (Dialogs.Confirm($"{what} needs administrator rights.\n\nRestart Purgia as administrator?"))
            if (Admin.RestartElevated()) Application.Current.Shutdown();
        return false;
    }

    private async Task LoadMapAsync()
    {
        if (!EnsureAdmin("Disk map")) return;
        await RunBusyAsync("Loading disk map…", async _ =>
        {
            LiveLog.Section($"Disk map {_drive}");
            var map = await Task.Run(() => Defragmenter.BuildMap(_drive, 2400));
            _map = map;
            MapCells = map.Used;
            UpdateMarks();
            long total = map.TotalClusters * map.ClusterSize, free = map.FreeClusters * map.ClusterSize;
            MapText = $"{_drive} · {ByteSize.Format(total)} · free {ByteSize.Format(free)} · 1 cell ≈ {ByteSize.Format(map.ClustersPerCell * map.ClusterSize)}";
            LiveLog.Done(MapText);
            StatusText = "Map loaded.";
        });
    }

    private void UpdateMarks()
    {
        if (_map is null) return;
        var marks = new bool[_map.Used.Length];
        foreach (var f in Files)
            foreach (var e in f.File.Extents)
                if (e.Lcn >= 0)
                {
                    long cell = e.Lcn / _map.ClustersPerCell;
                    if (cell < marks.Length) marks[cell] = true;
                }
        MapMarked = marks;
    }

    /// <summary>Analyze one folder (any file size)</summary>
    private async Task AnalyzeFolderAsync()
    {
        if (Dialogs.PickFolder(null, "Folder to analyze and defragment") is not { } folder) return;
        var drive = System.IO.Path.GetPathRoot(folder)?[..2] ?? "";
        if (!Drives.Contains(drive, StringComparer.OrdinalIgnoreCase))
        {
            Dialogs.Error("The folder must be on a local or external NTFS, FAT32 or exFAT drive.");
            return;
        }
        if (!string.Equals(Drive, drive, StringComparison.OrdinalIgnoreCase)) Drive = Drives.First(d => d.Equals(drive, StringComparison.OrdinalIgnoreCase));
        await AnalyzeAsync(folder);
    }

    private async Task AnalyzeAsync(string? folder)
    {
        var root = folder ?? _drive + "\\";
        long minSize = folder is null ? 1024 * 1024 : 0;
        Files.Clear();
        await RunBusyAsync($"Analyzing fragmentation of {root}…", async ct =>
        {
            var report = await Task.Run(() => Defragmenter.Analyze(root, minSize, folder is null ? 500 : 5000, new SyncProgress(p => _live = p), ct), ct);
            foreach (var f in report.Files) Files.Add(new FragRowVm(f));
            double pct = report.FilesChecked == 0 ? 0 : (double)report.FragmentedFiles / report.FilesChecked;
            Summary = $"{(folder is null ? "Checked files ≥ 1 MB" : "Checked files in " + folder)}: {report.FilesChecked:N0} · fragmented: {report.FragmentedFiles:N0} ({pct:P1})" +
                      (report.Files.Count > 0 ? $" · the worst has {report.Files[0].Fragments:N0} fragments" : "");
            UpdateMarks();
            StatusText = "Analysis finished.";
        }, () => _live);
    }

    private async Task DefragSelectedAsync()
    {
        if (_isSsd == true && !Dialogs.Confirm("This is an SSD. Defragmentation will not help it and only wears it out.\n\nReally continue?"))
            return;
        if (!EnsureAdmin("File defragmentation")) return;
        var rows = Files.Where(f => f.IsChecked).ToList();
        int improved = 0;
        var errors = new List<string>();
        await RunBusyAsync("Defragmenting files…", async ct =>
        {
            LiveLog.Section($"Defragmenting {rows.Count} files");
            foreach (var r in rows)
            {
                ct.ThrowIfCancellationRequested();
                r.State = "Moving…";
                _live = r.Path;
                try
                {
                    int before = r.Fragments;
                    int after = await Task.Run(() => Defragmenter.DefragmentFile(r.Path, ct), ct);
                    r.Fragments = after;
                    r.State = after <= 1 ? "✓ Contiguous" : $"{after} fragments";
                    r.IsChecked = after > 1;
                    if (after < before) improved++;
                    LiveLog.Done($"{before} → {after} fragments · {r.Path}");
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    r.State = "Error: " + ex.Message;
                    errors.Add($"{System.IO.Path.GetFileName(r.Path)}: {ex.Message}");
                    LiveLog.Warn($"{r.Path}: {ex.Message}");
                }
            }
            StatusText = $"Defragmented files: {improved} of {rows.Count}";
        }, () => _live);
        if (errors.Count > 0)
            Dialogs.Info($"Defragmented: {improved} of {rows.Count} files.\n\nNot moved:\n" + string.Join("\n", errors.Take(8)) +
                         (errors.Count > 8 ? $"\n… and {errors.Count - 8} more" : "") +
                         "\n\nFiles opened by running programs (with an exclusive lock) cannot be moved – close the program and try again.");
        if (_map is not null && LoadMapCommand.CanExecute(null)) LoadMapCommand.Execute(null);
    }

    private async Task RunDefragExeAsync(string args, string title)
    {
        if (!EnsureAdmin(title)) return;
        var tool = new SystemTool
        {
            Id = "defrag.custom", Name = title, Description = "", Action = ToolAction.RunCommand, RequiresAdmin = true,
            Commands = { ("defrag.exe", $"{_drive} {args}") },
        };
        await RunBusyAsync($"{title}…", async ct =>
        {
            int code = await SystemToolCatalog.RunAsync(tool, l => _live = l, ct);
            StatusText = code == 0 ? $"{title}: done." : $"{title}: code {code}.";
        }, () => _live);
    }

    /// <summary>IProgress without UI marshaling</summary>
    private sealed class SyncProgress(Action<string> report) : IProgress<string>
    {
        public void Report(string value) => report(value);
    }
}
