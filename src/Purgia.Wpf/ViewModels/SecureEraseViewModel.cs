using System.Collections.ObjectModel;
using System.Windows.Input;
using Purgia.Core.IO;
using Purgia.Core.SystemTools;
using Purgia.Core.Util;
using Purgia.Wpf.Mvvm;
using Purgia.Wpf.Services;

namespace Purgia.Wpf.ViewModels;

public sealed record DriveChoice(char Letter, string Text, long Free, string? Refusal, bool? Ssd, string Format, string Label, string Id)
{
    public override string ToString() => Text;
}

/// <summary>Irreversible erase of files, folders, free space, partitions and whole disks</summary>
public sealed class SecureEraseViewModel : PageViewModel
{
    private WipeMethod _method;
    private string? _selectedPath;
    private DriveChoice? _freeDrive, _partition;
    private Wiper.DiskInfo? _disk;
    private string _partitionConfirm = "", _diskConfirm = "";
    private bool _trim = true, _formatAfter = true, _prepareDisk = true, _confirmFiles, _confirmFree;
    private int _tab;
    private string _ssdNote = "";
    private char? _wantedDrive;
    private WipeProgress? _progress;

    public SecureEraseViewModel()
    {
        _method = WipeMethods.Get(App.Settings.EraseMethod);
        AddFilesCommand = new RelayCommand(() => { foreach (var f in Dialogs.OpenFiles("Files to erase")) AddPath(f); });
        AddFolderCommand = new RelayCommand(() => { foreach (var d in Dialogs.PickFolders("Folders to erase")) AddPath(d); });
        RemoveCommand = new RelayCommand(() => { if (SelectedPath is { } p) Paths.Remove(p); UpdateSsdNote(); }, () => SelectedPath is not null);
        ClearCommand = new RelayCommand(() => { Paths.Clear(); UpdateSsdNote(); }, () => Paths.Count > 0);
        EraseFilesCommand = new AsyncCommand(EraseFilesAsync, () => IsIdle && Paths.Count > 0 && ConfirmFiles);
        EraseFreeCommand = new AsyncCommand(EraseFreeAsync, () => IsIdle && FreeDrive is not null && ConfirmFree);
        ErasePartitionCommand = new AsyncCommand(ErasePartitionAsync, () => IsIdle && Partition is { Refusal: null } p &&
            PartitionConfirm.Trim().Equals(p.Letter.ToString(), StringComparison.OrdinalIgnoreCase));
        EraseDiskCommand = new AsyncCommand(EraseDiskAsync, () => IsIdle && Disk is { } d && Wiper.DiskRefusal(d) is null &&
            DiskConfirm.Trim().Equals($"ERASE {d.Number}", StringComparison.OrdinalIgnoreCase));
        RefreshCommand = new AsyncCommand(() => RefreshAsync(), () => IsIdle);
        // a changed list needs a new confirmation
        Paths.CollectionChanged += (_, _) => { OnPropertyChanged(nameof(HasPaths)); ConfirmFiles = false; };
    }

    public bool HasPaths => Paths.Count > 0;

    public override string Title => "Secure erase";
    public override string Glyph => "\uE72E"; // lock

    public IReadOnlyList<WipeMethod> Methods => WipeMethods.All;
    public WipeMethod Method
    {
        get => _method;
        set { if (value is not null && SetProperty(ref _method, value)) { OnPropertyChanged(nameof(MethodNote)); App.Settings.EraseMethod = value.Id; App.SaveSettings(); } }
    }
    public string MethodNote => _method.Note;

    public int Tab { get => _tab; set { if (SetProperty(ref _tab, value)) UpdateSsdNote(); } }
    public ObservableCollection<string> Paths { get; } = new();
    public string? SelectedPath { get => _selectedPath; set { if (SetProperty(ref _selectedPath, value)) CommandManager.InvalidateRequerySuggested(); } }
    public ObservableCollection<DriveChoice> Drives { get; } = new();
    public ObservableCollection<Wiper.DiskInfo> Disks { get; } = new();
    public DriveChoice? FreeDrive { get => _freeDrive; set { if (SetProperty(ref _freeDrive, value)) { ConfirmFree = false; UpdateSsdNote(); CommandManager.InvalidateRequerySuggested(); } } }
    public DriveChoice? Partition { get => _partition; set { if (SetProperty(ref _partition, value)) { OnPropertyChanged(nameof(PartitionInfo)); UpdateSsdNote(); CommandManager.InvalidateRequerySuggested(); } } }
    public Wiper.DiskInfo? Disk { get => _disk; set { if (SetProperty(ref _disk, value)) { OnPropertyChanged(nameof(DiskInfoText)); UpdateSsdNote(); CommandManager.InvalidateRequerySuggested(); } } }
    public string PartitionConfirm { get => _partitionConfirm; set { if (SetProperty(ref _partitionConfirm, value)) CommandManager.InvalidateRequerySuggested(); } }
    public string DiskConfirm { get => _diskConfirm; set { if (SetProperty(ref _diskConfirm, value)) CommandManager.InvalidateRequerySuggested(); } }
    public bool Trim { get => _trim; set => SetProperty(ref _trim, value); }
    /// <summary>"I understand this cannot be undone" - the erase buttons stay off until it is ticked</summary>
    public bool ConfirmFiles { get => _confirmFiles; set { if (SetProperty(ref _confirmFiles, value)) CommandManager.InvalidateRequerySuggested(); } }
    public bool ConfirmFree { get => _confirmFree; set { if (SetProperty(ref _confirmFree, value)) CommandManager.InvalidateRequerySuggested(); } }
    public bool FormatAfter { get => _formatAfter; set => SetProperty(ref _formatAfter, value); }
    public bool PrepareDisk { get => _prepareDisk; set => SetProperty(ref _prepareDisk, value); }
    public string SsdNote { get => _ssdNote; private set => SetProperty(ref _ssdNote, value); }
    public string PartitionInfo => Partition is null ? "" : Partition.Refusal is { } r ? $"Cannot be erased: {r}" :
        $"Everything on {Partition.Letter}: is overwritten and the partition is left without a file system. To confirm, type the drive letter {Partition.Letter}.";
    public string DiskInfoText => Disk is null ? "" : Wiper.DiskRefusal(Disk) is { } r ? $"Cannot be erased: {r}" :
        $"All partitions of disk {Disk.Number} are removed and every sector is overwritten. To confirm, type ERASE {Disk.Number}.";

    public ICommand AddFilesCommand { get; }
    public ICommand AddFolderCommand { get; }
    public ICommand RemoveCommand { get; }
    public ICommand ClearCommand { get; }
    public ICommand EraseFilesCommand { get; }
    public ICommand EraseFreeCommand { get; }
    public ICommand ErasePartitionCommand { get; }
    public ICommand EraseDiskCommand { get; }
    public ICommand RefreshCommand { get; }

    public override void OnActivated()
    {
        if (IsIdle) _ = RefreshAsync(StatusText); // drives may have been plugged in or removed
    }

    /// <summary>From the list buttons or the Explorer context menu</summary>
    public void AddPath(string path)
    {
        path = path.Trim('"');
        if (path.Length <= 3 && path.Length >= 2 && path[1] == ':')
        {
            // a whole drive from the context menu: offer its free space
            Tab = 1;
            _ = SelectDriveAsync(path[0]);
            return;
        }
        if (!Paths.Contains(path, StringComparer.OrdinalIgnoreCase) && (File.Exists(path) || Directory.Exists(path))) Paths.Add(path);
        Tab = 0;
        UpdateSsdNote();
        CommandManager.InvalidateRequerySuggested();
    }

    private async Task SelectDriveAsync(char letter)
    {
        _wantedDrive = letter; // also for a refresh that is already running
        if (IsIdle) await RefreshAsync();
    }

    /// <param name="result">Stays in the status line, e.g. how an erase ended</param>
    private async Task RefreshAsync(string result = "")
    {
        if (IsBusy) return;
        var drives = new List<DriveChoice>();
        List<Wiper.DiskInfo> disks = new();
        await RunBusyAsync("Reading drives...", async ct =>
        {
            drives = await Task.Run(() => DriveInfo.GetDrives()
                .Where(d => d.DriveType is DriveType.Fixed or DriveType.Removable && d.IsReady)
                .Select(d =>
                {
                    var letter = d.Name[0];
                    var label = d.VolumeLabel;
                    return new DriveChoice(letter, $"{d.Name.TrimEnd('\\')} {(label.Length > 0 ? label : d.DriveType == DriveType.Removable ? "Removable" : "Local disk")} - {ByteSize.Format(d.AvailableFreeSpace)} free of {ByteSize.Format(d.TotalSize)} ({d.DriveFormat})",
                        d.AvailableFreeSpace, Wiper.VolumeRefusal(letter), Wiper.IsSsd(d.Name), d.DriveFormat, label, Wiper.VolumeId(letter));
                }).ToList(), ct);
            disks = await Wiper.ListDisksAsync(ct);
        });
        var keepFree = _wantedDrive ?? FreeDrive?.Letter; var part = Partition; var disk = Disk;
        _wantedDrive = null;
        Drives.Clear();
        foreach (var d in drives) Drives.Add(d);
        Disks.Clear();
        foreach (var d in disks) Disks.Add(d);
        FreeDrive = Drives.FirstOrDefault(d => char.ToUpperInvariant(d.Letter) == char.ToUpperInvariant(keepFree ?? ' ')) ?? Drives.FirstOrDefault();
        Partition = Drives.FirstOrDefault(d => d.Letter == part?.Letter && d.Id == part.Id) ?? Drives.FirstOrDefault(d => d.Refusal is null);
        Disk = Disks.FirstOrDefault(d => disk is not null && d.IsSameAs(disk)) ?? Disks.FirstOrDefault(d => Wiper.DiskRefusal(d) is null);
        // another drive in its place needs a new confirmation
        if (Partition?.Id != part?.Id) PartitionConfirm = "";
        if (disk is null || Disk?.IsSameAs(disk) != true) DiskConfirm = "";
        StatusText = result;
    }

    private void UpdateSsdNote()
    {
        bool? ssd = Tab switch
        {
            0 => Paths.Select(Wiper.IsSsd).Any(s => s == true) ? true : null,
            1 => FreeDrive?.Ssd,
            2 => Partition?.Ssd,
            _ => Disk?.IsSsd,
        };
        SsdNote = ssd != true ? "" : Tab is 0 or 1
            ? "This is an SSD. The drive moves data around internally, so overwriting cannot reach every old copy of a file. Purgia sends TRIM afterwards so the drive erases the freed blocks itself - and BitLocker keeps data unreadable even then."
            : "This is an SSD. One pass is enough - more passes only wear the drive. A full overwrite reaches nearly every block; the drive manufacturer's secure erase tool can also reset reserved areas.";
    }

    private string LiveText()
    {
        var p = _progress;
        if (p is null) return "";
        var what = p.Verifying ? "verifying" : $"pass {p.Pass} of {p.Passes}";
        return $"{what} · {ByteSize.Format(p.Done)} of {ByteSize.Format(p.Total)}" + (p.Current.Length > 0 ? $" · {p.Current}" : "");
    }

    private async Task EraseFilesAsync()
    {
        var paths = Paths.ToList();
        var m = Method;
        if (!Dialogs.Confirm($"Erase {paths.Count} {(paths.Count == 1 ? "item" : "items")} for good with {m.Display}?\n\n" +
                             string.Join("\n", paths.Take(8).Select(p => "  " + p)) + (paths.Count > 8 ? "\n  ..." : "") +
                             "\n\nThe content is overwritten, the names are scrambled and nothing goes to the Recycle Bin. This cannot be undone.", "Secure erase"))
            return;
        WipeResult? r = null;
        _progress = new WipeProgress();
        await RunBusyAsync("Erasing...", async ct =>
        {
            _progress.Total = await Task.Run(() => paths.Sum(p => Wiper.Planned(Wiper.SizeOf(new[] { p }, ct), m)), ct);
            r = await Task.Run(() => Wiper.WipePaths(paths, m, _progress, ct), ct);
            if (Trim)
                foreach (var letter in paths.Where(p => Wiper.IsSsd(p) == true).Select(p => char.ToUpperInvariant(p[0])).Distinct())
                {
                    _progress.Current = $"TRIM {letter}:";
                    await Wiper.RetrimAsync(letter, ct);
                }
        }, LiveText, () => _progress?.Share);
        ConfirmFiles = false;
        foreach (var p in paths.Where(p => !File.Exists(p) && !Directory.Exists(p))) Paths.Remove(p); // also after a cancel
        if (r is null) return;
        App.AddStats(r.Bytes, r.Files);
        StatusText = $"Erased {r.Files} files ({ByteSize.Format(r.Bytes)})" + (r.Failed > 0 ? $", {r.Failed} could not be erased." : ".") +
                     (r.KeptElsewhere > 0 ? $" {r.KeptElsewhere} of them have another name on the drive (hard link), so their content stays there." : "") +
                     (r.WereCompressed > 0 ? $" {r.WereCompressed} of them were compressed. Windows unpacks such a file to a new place before it can be overwritten, so the old data can stay in the free space: erase the free space of the drive too." : "");
        LiveLog.Done(StatusText);
        if (r.Failed > 0 || r.VerifyFailed || r.KeptElsewhere > 0 || r.WereCompressed > 0)
            Dialogs.Info(StatusText + "\n\n" + string.Join("\n", r.Errors.Take(8)) +
                         (r.Failed > 0 ? "\n\nFiles in use stay untouched - close the programs that use them and try again." : ""));
    }

    private async Task EraseFreeAsync()
    {
        if (FreeDrive is not { } d) return;
        var m = Method;
        if (!Dialogs.Confirm($"Overwrite the free space of {d.Letter}: with {m.Display}?\n\n" +
                             $"Files you deleted earlier can no longer be recovered afterwards. Your files stay untouched. About {ByteSize.Format(d.Free)} is written per pass; " +
                             "the drive is full for a while, so do not save anything to it meanwhile.", "Erase free space"))
            return;
        WipeResult? r = null;
        _progress = new WipeProgress();
        await RunBusyAsync($"Erasing the free space of {d.Letter}:...", async ct =>
        {
            r = await Task.Run(() => Wiper.WipeFreeSpace($"{d.Letter}:\\", m, _progress, ct), ct);
            if (Trim && d.Ssd == true) { _progress.Current = "TRIM"; await Wiper.RetrimAsync(d.Letter, ct); }
        }, LiveText, () => _progress?.Share);
        ConfirmFree = false;
        if (r is null) return;
        if (r.Failed > 0 || r.NotReached > 0)
        {
            StatusText = $"Free space of {d.Letter}: was NOT completely overwritten. Written {ByteSize.Format(r.Bytes)}, not reached {ByteSize.Format(r.NotReached)}.";
            LiveLog.Warn(StatusText);
            Dialogs.Info(StatusText + "\n\n" + (r.Errors.Count > 0 ? string.Join("\n", r.Errors.Take(5)) : "Something else was freeing space meanwhile, or your account has a limited amount of space.") +
                         "\n\nFiles you deleted earlier may still be recoverable. Try again.");
            _ = RefreshAsync(StatusText);
            return;
        }
        StatusText = $"Free space of {d.Letter}: overwritten ({ByteSize.Format(r.Bytes)})" + (r.VerifyFailed ? " - the read-back did not match everywhere." : ".");
        LiveLog.Done(StatusText);
        _ = RefreshAsync(StatusText);
    }

    private async Task ErasePartitionAsync()
    {
        if (Partition is not { Refusal: null } d) return;
        var m = Method;
        if (!Admin.IsElevated) { Dialogs.Info("Erasing a partition needs administrator rights. Use Run as administrator at the bottom left."); return; }
        if (!Dialogs.Confirm($"LAST WARNING\n\nEverything on {d.Text} is destroyed with {m.Display}. Nothing can be recovered afterwards.\n\nErase {d.Letter}: now?", "Erase partition"))
            return;
        bool ok = false, done = false, ready = false;
        string problem = "";
        _progress = new WipeProgress();
        await RunBusyAsync($"Erasing partition {d.Letter}:...", async ct =>
        {
            ok = await Task.Run(() => Wiper.WipeVolume(d.Letter, d.Id, m, _progress, ct), ct);
            done = true;
            if (FormatAfter)
            {
                _progress.Current = "formatting";
                var fs = d.Format is "FAT32" or "exFAT" or "NTFS" ? d.Format : "NTFS";
                var (fok, err) = await Wiper.FormatVolumeAsync(d.Letter, fs, d.Label, ct);
                ready = fok;
                if (!fok) { Log.Write("FORMAT failed: " + err); problem = "\n\n" + err; }
            }
        }, LiveText, () => _progress?.Share);
        PartitionConfirm = "";
        if (!done) { _ = RefreshAsync(StatusText); return; }
        StatusText = $"Partition {d.Letter}: erased" + (ok ? "." : " - the read-back did not match everywhere.") + (!FormatAfter ? " Format it before use."
            : ready ? " It was formatted again." : " It was not formatted, do it in Windows before use.");
        LiveLog.Done(StatusText);
        Dialogs.Info(StatusText + problem);
        _ = RefreshAsync(StatusText);
    }

    private async Task EraseDiskAsync()
    {
        if (Disk is not { } d || Wiper.DiskRefusal(d) is not null) return;
        var m = Method;
        if (!Admin.IsElevated) { Dialogs.Info("Erasing a disk needs administrator rights. Use Run as administrator at the bottom left."); return; }
        if (!Dialogs.Confirm($"LAST WARNING\n\n{d.Display}\n\nAll partitions and all data on this disk are destroyed with {m.Display}. Nothing can be recovered afterwards.\n\nErase disk {d.Number} now?", "Erase disk"))
            return;
        bool ok = false, done = false, ready = false;
        string problem = "";
        _progress = new WipeProgress();
        await RunBusyAsync($"Erasing disk {d.Number}...", async ct =>
        {
            ok = await Wiper.WipeDiskAsync(d, m, _progress, l => _progress.Current = l, ct);
            done = true;
            if (PrepareDisk)
            {
                _progress.Current = "creating a partition";
                var (pok, err) = await Wiper.PrepareDiskAsync(d.Number, d.Bus.Equals("USB", StringComparison.OrdinalIgnoreCase) ? "exFAT" : "NTFS", "", ct);
                ready = pok;
                if (!pok) { Log.Write("PREPARE failed: " + err); problem = "\n\n" + err; }
            }
        }, LiveText, () => _progress?.Share);
        DiskConfirm = "";
        if (!done) { _ = RefreshAsync(StatusText); return; }
        StatusText = $"Disk {d.Number} erased" + (ok ? "." : " - the read-back did not match everywhere.") + (!PrepareDisk ? " Initialize it in Disk Management before use."
            : ready ? " It has one new empty partition." : " The new partition was not created, do it in Disk Management before use.");
        LiveLog.Done(StatusText);
        Dialogs.Info(StatusText + problem);
        _ = RefreshAsync(StatusText);
    }
}
