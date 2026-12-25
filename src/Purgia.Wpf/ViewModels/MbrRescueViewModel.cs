using System.Collections.ObjectModel;
using System.Windows.Input;
using Purgia.Core.DiskTest;
using Purgia.Core.Recovery;
using Purgia.Core.Recovery.Mbr;
using Purgia.Core.SystemTools;
using Purgia.Core.Util;
using Purgia.Wpf.Mvvm;
using Purgia.Wpf.Services;

namespace Purgia.Wpf.ViewModels;

/// <summary>MBR rescue: backup, restore and repair of the first sector of a disk. The disk Windows runs from can only be backed up</summary>
public sealed class MbrRescueViewModel : PageViewModel
{
    private const string FileFilter = "MBR backup|*" + MbrBackup.Extension;

    private DiskItemVm? _disk;
    private MbrCheck? _check;
    private string? _refusal;
    private bool _loaded;
    private string _title = "Loading disks…", _advice = "", _table = "", _note = "";
    private double _searched;
    private long _generation;

    public MbrRescueViewModel()
    {
        RefreshCommand = new AsyncCommand(LoadDisksAsync, () => IsIdle);
        BackupCommand = new RelayCommand(Backup, () => IsIdle && _disk is not null && (_check is { Sector.Length: MbrSector.Size } || !Admin.IsElevated));
        RestoreCommand = new AsyncCommand(RestoreAsync, () => CanWrite);
        FixCommand = new AsyncCommand(FixAsync, () => CanWrite && _check is { CanFix: true });
        SearchCommand = new AsyncCommand(SearchAsync, () => IsIdle && _disk is not null && (_check is { CanRebuild: true } || !Admin.IsElevated));
        WriteCommand = new AsyncCommand(WriteFoundAsync, () => CanWrite && _check is { CanRebuild: true } && Partitions.Any(p => p.IsChecked));
        OpenBackupsCommand = new RelayCommand(() => Dialogs.OpenFolder(MbrBackup.Folder));
    }

    public override string Title => "MBR rescue";
    public override string Glyph => "\uE90F";
    public override bool IsBeta => true;

    public ObservableCollection<DiskItemVm> Disks { get; } = new();
    public ObservableCollection<MbrPartitionVm> Partitions { get; } = new();

    public DiskItemVm? Disk
    {
        get => _disk;
        set
        {
            if (value is null || !SetProperty(ref _disk, value)) return;
            if (IsIdle) _ = CheckAsync();
        }
    }

    public string StateTitle { get => _title; private set => SetProperty(ref _title, value); }
    public string Advice { get => _advice; private set => SetProperty(ref _advice, value); }
    /// <summary>The partitions the MBR lists now, one per line</summary>
    public string Table { get => _table; private set => SetProperty(ref _table, value); }
    /// <summary>Why this disk is not written to</summary>
    public string Note { get => _note; private set => SetProperty(ref _note, value); }
    public bool IsProblem => _check is { IsProblem: true } || _check is null && !Admin.IsElevated;

    /// <summary>The disk was checked and Windows does not run from it</summary>
    private bool CanWrite => IsIdle && _disk is not null && _check is not null && _refusal is null;

    public ICommand RefreshCommand { get; }
    public ICommand BackupCommand { get; }
    public ICommand RestoreCommand { get; }
    public ICommand FixCommand { get; }
    public ICommand SearchCommand { get; }
    public ICommand WriteCommand { get; }
    public ICommand OpenBackupsCommand { get; }

    public override void OnActivated()
    {
        if (_loaded || IsBusy) return;
        _loaded = true;
        if (RefreshCommand.CanExecute(null)) RefreshCommand.Execute(null);
    }

    private async Task LoadDisksAsync()
    {
        var previous = _disk?.Info.Number;
        var disks = await Task.Run(DiskInventory.ListDisks);
        Disks.Clear();
        foreach (var d in disks) Disks.Add(new DiskItemVm(d));
        _disk = Disks.FirstOrDefault(d => d.Info.Number == previous) ?? Disks.FirstOrDefault();
        OnPropertyChanged(nameof(Disk));
        await CheckAsync();
    }

    /// <summary>Reads the first sector and shows what is in it</summary>
    private async Task CheckAsync()
    {
        long generation = ++_generation;
        _check = null;
        _refusal = null;
        Partitions.Clear();
        (StateTitle, Advice, Table, Note) = ("", "", "", "");
        OnPropertyChanged(nameof(IsProblem));
        CommandManager.InvalidateRequerySuggested();
        if (_disk is not { } disk) { StateTitle = "No disks found."; return; }
        if (!Admin.IsElevated)
        {
            StateTitle = "Administrator rights are needed";
            Advice = "The MBR is outside of all files, so Windows lets only an administrator read it. Click a button below to restart Purgia with the rights.";
            return;
        }
        MbrCheck check;
        string? refusal;
        try
        {
            check = await Task.Run(() => { using var d = MbrDisk.Open(disk.Info); return MbrCheck.Of(d); });
            if (generation != _generation) return; // another disk was picked meanwhile
            StateTitle = check.Title;
            Advice = check.Advice;
            Table = check.Sector.Length == 0 ? "" : string.Join("\n", MbrPlan.Describe(check.Sector, disk.Info.LogicalSectorSize));
            if (check.State is MbrState.NoTable or MbrState.Empty) Table = "";
            refusal = await MbrWriter.RefusalAsync(disk.Info, CancellationToken.None);
        }
        catch (Exception ex)
        {
            if (generation == _generation) (StateTitle, Advice) = ("The disk could not be read", ex.Message);
            return;
        }
        if (generation != _generation) return;
        _check = check;
        _refusal = refusal;
        Note = refusal ?? "";
        OnPropertyChanged(nameof(IsProblem));
        CommandManager.InvalidateRequerySuggested();
    }

    private void Backup()
    {
        if (_disk is not { } disk || !EnsureAdmin("Reading the MBR") || _check is not { } check) return;
        if (Dialogs.SaveFile(MbrBackup.FileName(disk.Info.Number), FileFilter) is not { } path) return;
        string checksum;
        try
        {
            using var d = MbrDisk.Open(disk.Info);
            if (!d.Read(0, MbrSector.Size).AsSpan().SequenceEqual(check.Sector))
            {
                Dialogs.Error("The disk changed since it was checked, so nothing was saved. Click Refresh and try it again.");
                return;
            }
            checksum = MbrBackup.Of(d, check.Sector).SaveChecked(path, d);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Dialogs.Error("The backup was not saved: " + ex.Message); return; }
        StatusText = $"MBR saved, checksum matches · {path}";
        Dialogs.Info($"The MBR is saved in:\n{path}\n\nThe checksum of the backup is the same as that of the MBR on the disk.\nSHA-256: {checksum}", Title);
        if (DiskInventory.DisksOf(Path.GetDirectoryName(path)!) is { } on && on.Contains(disk.Info.Number))
            Dialogs.Info("The backup is on the same disk whose MBR it holds. If that disk stops working, you will not get to it.\n\nCopy it to a USB stick or another disk.", Title);
    }

    private async Task RestoreAsync()
    {
        if (_disk is not { } disk || _check is not { } check) return;
        if (Dialogs.OpenFile(FileFilter, "Choose the backup of this disk") is not { } path) return;
        var backup = MbrBackup.Load(path);
        MbrPlan plan;
        using (var d = MbrDisk.Open(disk.Info)) plan = backup.Restore(d, check);
        await WriteAsync(disk.Info, plan, $"Put back the MBR from {backup.CreatedUtc.ToLocalTime():g}?");
    }

    private async Task FixAsync()
    {
        if (_disk is not { } disk || _check is not { } check) return;
        MbrPlan plan;
        using (var d = MbrDisk.Open(disk.Info)) plan = MbrPlan.Fix(d, check);
        await WriteAsync(disk.Info, plan, check.State == MbrState.ProtectiveMissing ? "Write the protective MBR again?" : "Put the end mark back?");
    }

    private async Task SearchAsync()
    {
        if (_disk is not { } disk || !EnsureAdmin("Searching for partitions") || _check is not { } check) return;
        Partitions.Clear();
        _searched = 0;
        await RunBusyAsync($"Searching for partitions on disk {disk.Info.Number}…", async ct =>
        {
            var found = await Task.Run(() => PartitionFinder.Scan(disk.Info.Path, new SyncProgress<double>(p => _searched = p), ct), ct);
            bool healthy = check.State == MbrState.Healthy;
            foreach (var p in found.OrderBy(p => p.Offset)) Partitions.Add(new MbrPartitionVm(p, healthy && p.InTable));
            int lost = Partitions.Count(p => p.CanChoose);
            StatusText = found.Count == 0 ? "No partition was found." : lost == 0 ? "All partitions found are in the table." : $"{lost} {Plural(lost, "partition is", "partitions are", "partitions are")} not in a valid table.";
        }, null, () => _searched);
    }

    private async Task WriteFoundAsync()
    {
        if (_disk is not { } disk || _check is not { } check) return;
        var chosen = Partitions.Where(p => p.IsChecked).Select(p => p.Partition).ToList();
        var plan = await Task.Run(() => { using var d = MbrDisk.Open(disk.Info); return MbrPlan.Rebuild(d, check, chosen); });
        await WriteAsync(disk.Info, plan, check.State == MbrState.Healthy ? "Add the chosen partitions to the table?" : "Write a new partition table?");
    }

    private async Task WriteAsync(DiskInfo disk, MbrPlan plan, string question)
    {
        var lines = MbrPlan.Describe(plan.After, disk.LogicalSectorSize);
        var text = $"WARNING: this is a new BETA feature and you can lose data.\n\n{question}\n\nDisk {disk.Number} · {disk.Model} · {ByteSize.Format(disk.Size)}\n\nThe table will be:\n" +
                   (lines.Count == 0 ? "(empty)" : string.Join("\n", lines)) +
                   string.Concat(plan.Notes.Select(n => "\n\n" + n)) +
                   "\n\nOnly the first sector of the disk is changed. Purgia saves the present one first, so you can go back. If there are files on the disk you cannot lose, copy them away with File recovery before you continue.";
        if (!Dialogs.Confirm(text, Title)) return;

        MbrWritten? written = null;
        await RunBusyAsync($"Writing the MBR of disk {disk.Number}…", async ct => written = await MbrWriter.WriteAsync(disk, plan, ct));
        await CheckAsync();
        if (written is null) return;
        StatusText = "The MBR was written and read back.";
        Dialogs.Info("Done. The MBR was written and read back.\n\nIf the partitions do not appear in Explorer in a while, unplug the disk and plug it in again, or restart the PC. If Windows offers to format a partition, refuse.\n\n" +
                     $"The previous MBR is saved in:\n{written.Backup}\n\nChecksums (SHA-256) were compared and match:\nOld MBR on the disk and in the backup: {written.OldChecksum}\nNew MBR as planned and on the disk: {written.NewChecksum}", Title);
    }
}

/// <summary>A partition found on the disk</summary>
/// <param name="kept">In the healthy table already, nothing to choose</param>
public sealed class MbrPartitionVm(FoundPartition partition, bool kept) : ObservableObject
{
    private bool _checked;

    public FoundPartition Partition { get; } = partition;
    public bool CanChoose { get; } = !kept;
    public bool IsChecked { get => _checked; set { if (CanChoose && SetProperty(ref _checked, value)) CommandManager.InvalidateRequerySuggested(); } }
    public string Name => $"{Partition.FileSystem} partition at {ByteSize.Format(Partition.Offset)}";
    public string FileSystem => Partition.FileSystem;
    public long Offset => Partition.Offset;
    public long Size => Partition.Size;
    public string State => kept ? "In the table" : "Not in a valid table";
}
