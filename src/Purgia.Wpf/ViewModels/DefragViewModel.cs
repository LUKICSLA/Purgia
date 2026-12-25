using System.Collections.ObjectModel;
using System.Windows.Input;
using Purgia.Core.Defrag;
using Purgia.Core.Recovery;
using Purgia.Core.SystemTools;
using Purgia.Core.Util;
using Purgia.Wpf.Mvvm;
using Purgia.Wpf.Services;

namespace Purgia.Wpf.ViewModels;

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
        int? restorePoints = _format == "NTFS" ? null : 0; // other file systems have none
        if (restorePoints is null)
        {
            bool cancelled = true;
            await RunBusyAsync("Looking for restore points…", async ct =>
            {
                try { restorePoints = (await ShadowCopies.ListAsync(ct)).Count(s => s.Drive.Equals(_drive, StringComparison.OrdinalIgnoreCase)); }
                catch (Exception ex) when (ex is not OperationCanceledException) { Log.Write("DEFRAG restore points not listed: " + ex.Message); }
                cancelled = false;
            });
            if (cancelled) return;
            StatusText = "";
        }
        if (!Dialogs.Confirm($"Purgia will {what} on {_drive}.\n\n{Defragmenter.SideEffects(restorePoints)}\n\nIt may take a long time; the PC can be used meanwhile and the operation can be cancelled at any time. Files opened exclusively by running programs are skipped.\n\nContinue?", "Defragment drive"))
            return;

        var result = new DefragRunResult();
        int moved = 0;
        bool finished = false;
        void Moved(int files) => moved = files;
        Files.Clear();
        await RunBusyAsync($"Defragmenting {_drive}…", async ct =>
        {
            var progress = new SyncProgress<string>(p => _live = p);
            if (mode == 4)
            {
                moved = await Task.Run(() => Defragmenter.MoveLargeFilesToEnd(_drive, new DefragOptions().MaxConsolidateFileSize, progress, ct, Moved), ct);
                Summary = $"Moved {moved:N0} large files to the end of the drive";
            }
            else if (mode == 3)
            {
                var (bits, clusters) = await Task.Run(() => Defragmenter.ReadVolumeBitmap(_drive), ct);
                long before = Defragmenter.LargestFreeRun(bits, clusters);
                moved = await Task.Run(() => Defragmenter.ConsolidateFreeSpace(_drive, new DefragOptions().MaxConsolidateFileSize, progress, ct, Moved), ct);
                (bits, clusters) = await Task.Run(() => Defragmenter.ReadVolumeBitmap(_drive), ct);
                long after = Defragmenter.LargestFreeRun(bits, clusters);
                int cs = Defragmenter.GetClusterSize(_drive, clusters);
                Summary = $"Moved {moved:N0} files · largest free block {ByteSize.Format(before * cs)} → {ByteSize.Format(after * cs)}";
            }
            else
            {
                var options = mode switch { 0 => DefragOptions.Quick, 1 => DefragOptions.Full, _ => DefragOptions.Layout };
                await Task.Run(() => Defragmenter.DefragmentDrive(_drive, options, progress, ct, result), ct);
                Summary = $"Defragmented {result.Defragmented:N0} of {result.Candidates:N0} files · fragments {result.FragmentsBefore:N0} → {result.FragmentsAfter:N0}" +
                          (options.MoveLargeToEnd ? $" · {result.MovedToEnd:N0} large files to the end" : "") +
                          (options.ConsolidateFreeSpace ? $" · moved {result.MovedForFreeSpace:N0} files" : "") +
                          $" · largest free block {ByteSize.Format(result.LargestFreeBefore * result.ClusterSize)} → {ByteSize.Format(result.LargestFreeAfter * result.ClusterSize)}";
            }
            StatusText = "Defragmentation finished.";
            finished = true;
        }, () => _live);

        if (!finished) Summary = mode >= 3 ? $"Stopped. Until then: moved {moved:N0} files" : result.Until();
        if (finished && result is { Failed: > 0 } r)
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
            var report = await Task.Run(() => Defragmenter.Analyze(root, minSize, folder is null ? 500 : 5000, new SyncProgress<string>(p => _live = p), ct), ct);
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
            var map = new FreeSpaceMap();
            foreach (var r in rows)
            {
                ct.ThrowIfCancellationRequested();
                r.State = "Moving…";
                _live = r.Path;
                try
                {
                    int before = r.Fragments;
                    int after = await Task.Run(() => Defragmenter.DefragmentFile(r.Path, ct, map), ct);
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
            Dialogs.Info($"Defragmented: {improved} of {rows.Count} files.\n\nNot moved:\n" + Dialogs.List(errors, 8) +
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
}
