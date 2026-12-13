using System.Collections.ObjectModel;
using System.Text;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using Purgia.Core.DiskTest;
using Purgia.Core.SystemTools;
using Purgia.Core.Util;
using Purgia.Wpf.Mvvm;
using Purgia.Wpf.Services;

namespace Purgia.Wpf.ViewModels;

/// <summary>Surface test: reads (or verifies) every sector of a disk, shows response times, finds bad sectors and the files on them</summary>
public sealed class SurfaceScanViewModel : PageViewModel
{
    private const int MapCellCount = 1500;

    private DiskItemVm? _disk;
    private DiskMap? _map;
    private RangeItemVm? _range;
    private int _modeIndex;
    private string _blockSize = "1 MB";
    private bool _pinpoint = true;
    private string _diskText = "Loading disks…";
    private string _diskNote = "";
    private bool _diskWarning;
    private byte[] _mapCells = Array.Empty<byte>();
    private string _mapText = "The map fills in while the test runs. Nothing is written to the disk.";
    private double[] _speedHistory = Array.Empty<double>();
    private string _speedText = "";
    private string _progressText = "";
    private string _summary = "";
    private string? _checkVolume;
    private string _checkText = "";
    private bool _loaded;
    private volatile string _live = "";

    private SurfaceScanProgress? _progress;
    private SurfaceScanResult? _result;
    private DiskMap? _resultMap;

    public SurfaceScanViewModel()
    {
        RefreshCommand = new AsyncCommand(LoadDisksAsync, () => IsIdle);
        ScanCommand = new AsyncCommand(ScanAsync, () => IsIdle && _disk is not null && _range is not null);
        MapFilesCommand = new AsyncCommand(MapFilesAsync, () => IsIdle && _result is { BadSectors.Count: > 0 });
        ExportCommand = new RelayCommand(Export, () => IsIdle && Problems.Count > 0);
        CheckFsCommand = new AsyncCommand(() => ChkdskAsync(false), () => IsIdle && _checkVolume is not null);
        RepairFsCommand = new AsyncCommand(() => ChkdskAsync(true), () => IsIdle && _checkVolume is not null);
        ResetCounts();
    }

    public override string Title => "Surface test";
    public override string Glyph => "";

    // ------------------------------------------------------------------ bindable state

    public ObservableCollection<DiskItemVm> Disks { get; } = new();
    public ObservableCollection<AreaRowVm> Areas { get; } = new();
    public ObservableCollection<RangeItemVm> Ranges { get; } = new();
    public ObservableCollection<ClassCountVm> Counts { get; } = new();
    public ObservableCollection<ProblemRowVm> Problems { get; } = new();
    public ObservableCollection<string> CheckVolumes { get; } = new();

    public List<string> Modes { get; } = new()
    {
        "Read – reads every sector (most thorough)",
        "Verify – the drive checks sectors itself (faster)",
    };
    public List<string> BlockSizes { get; } = new() { "256 KB", "1 MB", "4 MB" };

    public DiskItemVm? Disk
    {
        get => _disk;
        set
        {
            if (value is null || !SetProperty(ref _disk, value)) return;
            if (IsIdle) _ = LoadLayoutAsync();
        }
    }

    public RangeItemVm? Range { get => _range; set => SetProperty(ref _range, value); }
    public int ModeIndex { get => _modeIndex; set => SetProperty(ref _modeIndex, value); }
    public string BlockSize { get => _blockSize; set => SetProperty(ref _blockSize, value); }
    public bool Pinpoint { get => _pinpoint; set => SetProperty(ref _pinpoint, value); }
    public string DiskText { get => _diskText; private set => SetProperty(ref _diskText, value); }
    public string DiskNote { get => _diskNote; private set => SetProperty(ref _diskNote, value); }
    public bool DiskWarning { get => _diskWarning; private set => SetProperty(ref _diskWarning, value); }
    public byte[] MapCells { get => _mapCells; private set => SetProperty(ref _mapCells, value); }
    public string MapText { get => _mapText; private set => SetProperty(ref _mapText, value); }
    public double[] SpeedHistory
    {
        get => _speedHistory;
        private set { if (SetProperty(ref _speedHistory, value)) OnPropertyChanged(nameof(SpeedCapacity)); }
    }
    /// <summary>The speed graph always spans the full width – left = start of the range</summary>
    public int SpeedCapacity => Math.Max(2, _speedHistory.Length);
    public string SpeedText { get => _speedText; private set => SetProperty(ref _speedText, value); }
    public string ProgressText { get => _progressText; private set => SetProperty(ref _progressText, value); }
    public string Summary { get => _summary; private set => SetProperty(ref _summary, value); }
    public string CheckText { get => _checkText; private set => SetProperty(ref _checkText, value); }

    public string? CheckVolume
    {
        get => _checkVolume;
        set
        {
            if (!SetProperty(ref _checkVolume, value)) return;
            UpdateCheckText();
            CommandManager.InvalidateRequerySuggested();
        }
    }

    public ICommand RefreshCommand { get; }
    public ICommand ScanCommand { get; }
    public ICommand MapFilesCommand { get; }
    public ICommand ExportCommand { get; }
    public ICommand CheckFsCommand { get; }
    public ICommand RepairFsCommand { get; }

    public override void OnActivated()
    {
        if (_loaded || IsBusy) return;
        _loaded = true;
        if (RefreshCommand.CanExecute(null)) RefreshCommand.Execute(null);
    }

    // ------------------------------------------------------------------ disks and partitions

    private async Task LoadDisksAsync()
    {
        var previous = _disk?.Info.Number;
        List<DiskInfo> disks;
        try { disks = await Task.Run(() => DiskInventory.ListDisks()); }
        catch (Exception ex) { Dialogs.Error(ex.Message); return; }
        Disks.Clear();
        foreach (var d in disks) Disks.Add(new DiskItemVm(d));
        if (Disks.Count == 0)
        {
            DiskText = "No disks found.";
            return;
        }
        // start with the disk Windows runs from
        int? system = await Task.Run(() => SystemDiskNumber(disks));
        _disk = Disks.FirstOrDefault(d => d.Info.Number == previous) ?? Disks.FirstOrDefault(d => d.Info.Number == system) ?? Disks[0];
        OnPropertyChanged(nameof(Disk));
        await LoadLayoutAsync();
    }

    private static int? SystemDiskNumber(List<DiskInfo> disks)
    {
        try
        {
            var sys = System.IO.Path.GetPathRoot(Environment.SystemDirectory)?[..2];
            foreach (var d in disks)
                if (DiskInventory.ReadLayout(d).Partitions.Any(x => string.Equals(x.Letter, sys, StringComparison.OrdinalIgnoreCase)))
                    return d.Number;
        }
        catch { }
        return null;
    }

    private async Task LoadLayoutAsync()
    {
        if (_disk is not { } disk) return;
        DiskMap map;
        try { map = await Task.Run(() => DiskInventory.ReadLayout(disk.Info)); }
        catch (Exception ex)
        {
            DiskText = $"{disk.Info.Model}: the partition table could not be read ({ex.Message}).";
            return;
        }
        if (!ReferenceEquals(disk, _disk)) return; // another disk was picked meanwhile
        _map = map;

        Areas.Clear();
        foreach (var area in map.Areas.Where(x => x.Length >= 1 << 20 || x.Kind == AreaKind.Partition)) Areas.Add(new AreaRowVm(area));

        Ranges.Clear();
        Ranges.Add(new RangeItemVm($"Whole disk · {ByteSize.Format(disk.Info.Size)}", 0, disk.Info.Size));
        foreach (var area in map.Areas.Where(x => x.Kind != AreaKind.PartitionTable && x.Length >= 1 << 20))
            Ranges.Add(new RangeItemVm(area.Describe(), area.Offset, area.Length));
        Range = Ranges[0];

        CheckVolumes.Clear();
        foreach (var area in map.Partitions.Where(x => x.Letter is not null))
            CheckVolumes.Add($"{area.Letter} · {area.WindowsFs ?? area.Fs?.Name ?? "?"}{(area.DisplayLabel.Length > 0 ? " · " + area.DisplayLabel : "")}");
        CheckVolume = CheckVolumes.FirstOrDefault(v => ChkdskRunner.Supports(FsOf(v)));
        UpdateCheckText();

        var i = disk.Info;
        var parts = map.Partitions.Count();
        DiskText = $"{i.Model} · {ByteSize.Format(i.Size)}" + (i.Bus.Length > 0 ? $" · {i.Bus}" : "") + $" · {i.MediaText} · " +
                   $"sector {i.LogicalSectorSize} B" + (i.PhysicalSectorSize != i.LogicalSectorSize ? $" (physical {i.PhysicalSectorSize} B)" : "") +
                   $" · {(map.Style == "RAW" ? "no partition table" : map.Style)} · {parts} {Plural(parts, "partition", "partitions", "partitions")}";
        var notes = new List<string>();
        if (!Admin.IsElevated) notes.Add("The test reads the disk directly – it needs administrator rights. File systems inside partitions are recognized only as administrator.");
        if (i.IsSsd == true) notes.Add("SSD: reading does not wear it. The controller hides worn cells by itself, so any read error on an SSD means the drive is failing – back it up.");
        else if (i.IsSsd == false) notes.Add("HDD: a full read takes about 2–3 hours per TB. Slow blocks (orange, red) are sectors the drive had to re-read – the first sign of wear.");
        if (i.Bus == "USB") notes.Add("USB: some USB adapters report errors imprecisely and the verify mode may not be available.");
        notes.Add("The test only reads – it is safe for every file system, also Linux and Mac partitions and BitLocker drives.");
        DiskNote = string.Join(" ", notes);
        DiskWarning = !Admin.IsElevated;

        // a finished test of this disk stays visible, otherwise clear
        if (_resultMap?.Disk.Number != i.Number)
        {
            _result = null;
            _resultMap = null;
            Problems.Clear();
            MapCells = Array.Empty<byte>();
            SpeedHistory = Array.Empty<double>();
            SpeedText = ProgressText = Summary = "";
            MapText = "The map fills in while the test runs. Nothing is written to the disk.";
            ResetCounts();
        }
        CommandManager.InvalidateRequerySuggested();
    }

    // ------------------------------------------------------------------ scan

    private async Task ScanAsync()
    {
        if (_disk is not { } disk || _range is not { } range || _map is not { } map) return;
        if (!EnsureAdmin("The surface test")) return;

        var options = new SurfaceScanOptions
        {
            Mode = ModeIndex == 1 ? ScanMode.Verify : ScanMode.Read,
            Offset = range.Offset,
            Length = range.Length,
            BlockSize = BlockSize switch { "256 KB" => 256 * 1024, "4 MB" => 4 << 20, _ => 1 << 20 },
            Pinpoint = Pinpoint,
        };
        var progress = new SurfaceScanProgress();
        _progress = progress;
        _result = null;
        _resultMap = map;
        Problems.Clear();
        ResetCounts();
        Summary = "";

        var timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(400) };
        timer.Tick += (_, _) => RefreshLive(progress);
        timer.Start();
        SurfaceScanResult? result = null;
        try
        {
            await RunBusyAsync($"Surface test of disk {disk.Info.Number}…", async ct =>
            {
                result = await Task.Run(() => SurfaceScanner.Run(disk.Info, options, progress, ct), CancellationToken.None);
                RefreshLive(progress);
                _result = result;
                ShowResult(result, map);

                // with administrator rights the affected files are looked up right away (FAT walks can take a while - cancellable)
                if (result.BadSectors.Count > 0 && !ct.IsCancellationRequested)
                {
                    StatusText = "Finding affected files…";
                    var items = await Task.Run(() => BadSectorMapper.Map(map, result.BadSectors, new SyncProgress(p => _live = p), ct), ct);
                    ShowAffected(items, result, map);
                }
                StatusText = result.Completed ? "Surface test finished." : result.AbortReason is null ? "Surface test stopped." : "Surface test stopped – " + result.AbortReason;
            }, () => _live, () => progress.Fraction);
        }
        finally
        {
            timer.Stop();
        }
        if (result?.AbortReason is { } reason) Dialogs.Error(reason, "Surface test");
        CommandManager.InvalidateRequerySuggested();
    }

    private void RefreshLive(SurfaceScanProgress p)
    {
        if (p.Blocks.Length == 0) return;
        MapCells = BuildCells(p.Blocks, MapCellCount);
        long perCell = (long)Math.Ceiling(p.Blocks.Length / (double)Math.Min(MapCellCount, p.Blocks.Length)) * p.BlockSize;
        MapText = $"{ByteSize.Format(p.RangeOffset)} – {ByteSize.Format(p.RangeOffset + p.RangeLength)} · 1 cell ≈ {ByteSize.Format(perCell)} · block {ByteSize.Format(p.BlockSize)}";

        for (int c = 0; c < Counts.Count; c++) Counts[c].Count = p.ClassCounts[Counts[c].Class];

        var speeds = p.SpeedHistory();
        double max = speeds.Length == 0 ? 0 : speeds.Max();
        SpeedHistory = max <= 0 ? Array.Empty<double>() : speeds.Select(s => s / max).ToArray();
        double avg = p.Clock.Elapsed.TotalSeconds > 0 ? p.BytesDone / 1e6 / p.Clock.Elapsed.TotalSeconds : 0;
        SpeedText = speeds.Length == 0 && p.CurrentMBps <= 0 ? "" :
            $"now {p.CurrentMBps:N0} MB/s · average {avg:N0} · max {max:N0} · min {(speeds.Length > 0 ? speeds.Min() : 0):N0} MB/s";

        var remaining = p.Remaining;
        ProgressText = $"{p.Fraction:P1} · {ByteSize.Format(p.BytesDone)} of {ByteSize.Format(p.RangeLength)} · elapsed {Format(p.Clock.Elapsed)}" +
                       (remaining is { } r && p.Clock.IsRunning ? $" · about {Format(r)} left" : "") +
                       (p.BadSectorBytes > 0 ? $" · bad {ByteSize.Format(p.BadSectorBytes)}" : "");
        if (p.Clock.IsRunning) _live = p.Phase;
    }

    /// <summary>Worst class per cell; partly scanned cells show what has been scanned so far</summary>
    public static byte[] BuildCells(byte[] blocks, int maxCells)
    {
        int cells = Math.Min(maxCells, blocks.Length);
        var result = new byte[cells];
        double per = blocks.Length / (double)cells;
        for (int c = 0; c < cells; c++)
        {
            int from = (int)(c * per), to = Math.Min(blocks.Length, Math.Max(from + 1, (int)((c + 1) * per)));
            byte worst = 0;
            for (int i = from; i < to; i++) if (blocks[i] > worst) worst = blocks[i];
            result[c] = worst;
        }
        return result;
    }

    private void ShowResult(SurfaceScanResult r, DiskMap map)
    {
        Problems.Clear();
        int sector = map.Disk.LogicalSectorSize;
        foreach (var b in r.BadSectors)
            Problems.Add(new ProblemRowVm(true, b.Offset, b.Length, sector, b.ErrorText, map.Find(b.Offset)?.Describe() ?? "", "Looking up…", Impact.Unknown, null));
        foreach (var s in r.SlowBlocks.OrderByDescending(s => s.Milliseconds).Take(500))
            Problems.Add(new ProblemRowVm(false, s.Offset, s.Length, sector, $"{s.Milliseconds:N0} ms", map.Find(s.Offset)?.Describe() ?? "",
                "Readable, but slow – the drive had to retry", Impact.None, "Watch it: if more slow blocks appear in the next test, the drive is wearing out."));
        long bad = r.BadSectors.Sum(b => b.Length);
        Summary = (r.Completed ? "" : "Stopped early · ") +
                  $"{ByteSize.Format(r.BytesScanned)} in {Format(r.Elapsed)} · {r.AverageMBps:N0} MB/s · " +
                  (bad == 0 ? "no bad sectors" : $"bad sectors: {bad / sector:N0} ({ByteSize.Format(bad)})") +
                  $" · slow blocks: {r.SlowCount:N0}";
    }

    private void ShowAffected(List<AffectedItem> items, SurfaceScanResult r, DiskMap map)
    {
        var slow = Problems.Where(p => !p.IsBad).ToList();
        Problems.Clear();
        int sector = map.Disk.LogicalSectorSize;
        foreach (var it in items)
        {
            var err = r.BadSectors.FirstOrDefault(b => it.DiskOffset >= b.Offset && it.DiskOffset < b.Offset + b.Length);
            Problems.Add(new ProblemRowVm(true, it.DiskOffset, it.Length, sector, err.Length > 0 ? err.ErrorText : "unreadable", it.Location, it.What, it.Impact, it.Hint));
        }
        foreach (var s in slow) Problems.Add(s);
        int files = items.Count(i => i.Impact == Impact.File), meta = items.Count(i => i.Impact == Impact.Metadata);
        if (files + meta > 0)
            Summary += $" · affected: {files:N0} {Plural(files, "file", "files", "files")}" + (meta > 0 ? $", {meta:N0} × file system structures" : "");
        else if (items.Count > 0 && items.All(i => i.Impact == Impact.None))
            Summary += " · no files affected (free or unallocated space)";
    }

    private async Task MapFilesAsync()
    {
        if (_result is not { } r || _resultMap is not { } oldMap) return;
        if (!EnsureAdmin("Finding affected files")) return;
        await RunBusyAsync("Finding affected files…", async ct =>
        {
            // re-read the layout: a drive letter may have been assigned since the test
            var map = await Task.Run(() => DiskInventory.ReadLayout(oldMap.Disk), ct);
            _resultMap = map;
            var items = await Task.Run(() => BadSectorMapper.Map(map, r.BadSectors, new SyncProgress(p => _live = p), ct), ct);
            ShowResult(r, map);
            ShowAffected(items, r, map);
            StatusText = "Affected files found.";
        }, () => _live);
    }

    // ------------------------------------------------------------------ chkdsk

    private static string FsOf(string? volumeItem) => volumeItem?.Split(" · ") is { Length: >= 2 } p ? p[1] : "";

    private void UpdateCheckText()
    {
        var fs = FsOf(_checkVolume);
        CheckText = _checkVolume is null
            ? CheckVolumes.Count == 0 ? "No partition of this disk has a drive letter – Windows file system checks need one." : ""
            : fs == "ReFS" ? "ReFS repairs itself (integrity streams) – chkdsk does not support it."
            : !ChkdskSupported(fs) ? $"{fs}: Windows cannot check this file system – use the tools of the system that created it."
            : "Check only reads; Repair (chkdsk /r) fixes the file system, marks bad sectors and moves readable data away from them.";
    }

    private static bool ChkdskSupported(string fs) => ChkdskRunner.Supports(fs);

    private async Task ChkdskAsync(bool repair)
    {
        if (_checkVolume is not { } item) return;
        var drive = item[..2];
        var fs = FsOf(item);
        if (!ChkdskSupported(fs))
        {
            Dialogs.Info(fs == "ReFS" ? "ReFS volumes repair themselves – chkdsk does not support ReFS." : $"chkdsk cannot check {fs}.");
            return;
        }
        if (!EnsureAdmin("The file system check")) return;
        bool system = ChkdskRunner.IsSystemDrive(drive);
        if (repair)
        {
            var text = system
                ? $"{drive} is the Windows drive and cannot be repaired while Windows runs. chkdsk /r will be scheduled for the next restart – it then runs before Windows starts and can take hours on a large hard drive.\n\nDo not turn the PC off while it runs."
                : $"chkdsk /r will repair the file system on {drive}, read every sector and mark bad ones so they are never used again; readable data is moved away from them.\n\nThe drive is dismounted first – programs with files open on {drive} lose access to them (save your work). It can take hours on a large hard drive; do not disconnect it meanwhile.";
            if (!Dialogs.Confirm(text + "\n\nContinue?", "Repair file system")) return;
        }

        ChkdskResult? result = null;
        await RunBusyAsync(repair ? $"chkdsk /r on {drive}…" : $"Checking {drive}…", async ct =>
        {
            result = await ChkdskRunner.RunAsync(drive, repair, line => _live = line, ct);
            StatusText = result.Summary;
        }, () => _live);
        if (result is null) return;
        var tail = string.Join("\n", result.Output.TakeLast(14));
        Dialogs.Info(result.Summary + (tail.Length > 0 ? "\n\n" + tail : ""), repair ? "Repair file system" : "File system check");
    }

    // ------------------------------------------------------------------ export

    private void Export()
    {
        var name = $"surface-test-disk{_resultMap?.Disk.Number ?? _disk?.Info.Number ?? 0}-{DateTime.Now:yyyy-MM-dd}.csv";
        var path = Dialogs.SaveFile(name);
        if (path is null) return;
        static string Q(string? v) => "\"" + (v ?? "").Replace("\"", "\"\"") + "\"";
        var sb = new StringBuilder("Kind;Offset;LBA;Size;Error / time;Location;Affected;Impact;Hint\r\n");
        foreach (var p in Problems)
            sb.Append(Q(p.KindText)).Append(';').Append(p.Offset).Append(';').Append(p.Lba).Append(';').Append(p.Length).Append(';')
              .Append(Q(p.Detail)).Append(';').Append(Q(p.Location)).Append(';').Append(Q(p.What)).Append(';').Append(Q(p.ImpactText)).Append(';')
              .Append(Q(p.Hint)).Append("\r\n");
        try
        {
            System.IO.File.WriteAllText(path, sb.ToString(), new UTF8Encoding(true));
            StatusText = $"Exported {Problems.Count:N0} rows · {path}";
        }
        catch (Exception ex) { Dialogs.Error($"Export failed: {ex.Message}"); }
    }

    // ------------------------------------------------------------------ helpers

    private void ResetCounts()
    {
        Counts.Clear();
        Counts.Add(new ClassCountVm(1, "< 5 ms"));
        Counts.Add(new ClassCountVm(2, "< 20 ms"));
        Counts.Add(new ClassCountVm(3, "< 50 ms"));
        Counts.Add(new ClassCountVm(4, "< 150 ms"));
        Counts.Add(new ClassCountVm(5, "< 500 ms"));
        Counts.Add(new ClassCountVm(6, "≥ 500 ms"));
        Counts.Add(new ClassCountVm(7, "Unreadable"));
    }

    private static string Format(TimeSpan t) => t.TotalHours >= 1 ? $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}" : $"{t.Minutes}:{t.Seconds:00}";

    private bool EnsureAdmin(string what)
    {
        if (Admin.IsElevated) return true;
        if (Dialogs.Confirm($"{what} needs administrator rights.\n\nRestart Purgia as administrator?"))
            if (Admin.RestartElevated()) Application.Current.Shutdown();
        return false;
    }

    private sealed class SyncProgress(Action<string> report) : IProgress<string>
    {
        public void Report(string value) => report(value);
    }
}

public sealed class DiskItemVm(DiskInfo info)
{
    public DiskInfo Info { get; } = info;
    public string Display => $"Disk {Info.Number} · {Info.Model} · {ByteSize.Format(Info.Size)}";
    public override string ToString() => Display;
}

public sealed class RangeItemVm(string display, long offset, long length)
{
    public string Display { get; } = display;
    public long Offset { get; } = offset;
    public long Length { get; } = length;
    public override string ToString() => Display;
}

public sealed class AreaRowVm(DiskArea area)
{
    public DiskArea Area { get; } = area;
    public string Number => Area.Kind == AreaKind.Partition && Area.Number > 0 ? Area.Number.ToString() : "";
    public string Letter => Area.Letter ?? (Area.MountPoints.Count > 0 ? Area.MountPoints[0] : "");
    public string FileSystem => Area.FileSystemText;
    public string Label => Area.DisplayLabel;
    public string Type => Area.Kind == AreaKind.Partition ? Area.TypeName : "";
    public long Offset => Area.Offset;
    public long Length => Area.Length;
    public bool IsGap => Area.Kind != AreaKind.Partition;
    public string Tip => Area.Fs is { } fs
        ? $"{fs.Name} ({fs.Family})" + (fs.BlockSize > 0 ? $" · block {ByteSize.Format(fs.BlockSize)}" : "") + (Area.VolumePath is { } v ? "\n" + v : "")
        : Area.VolumePath ?? "";
}

public sealed class ClassCountVm(int cls, string label) : ObservableObject
{
    private long _count;
    public int Class { get; } = cls;
    public string Label { get; } = label;
    public long Count { get => _count; set => SetProperty(ref _count, value); }
}

public sealed class ProblemRowVm(bool isBad, long offset, long length, int sector, string detail, string location, string what, Impact impact, string? hint)
{
    public bool IsBad { get; } = isBad;
    public long Offset { get; } = offset;
    public long Length { get; } = length;
    public long Lba { get; } = offset / Math.Max(1, sector);
    public string Detail { get; } = detail;
    public string Location { get; } = location;
    public string What { get; } = what;
    public Impact Impact { get; } = impact;
    public string? Hint { get; } = hint;
    public string KindText => IsBad ? "Unreadable" : "Slow";
    public string ImpactText => !IsBad ? "Weak" : Impact switch
    {
        Impact.File => "File damaged",
        Impact.Metadata => "File system",
        Impact.None => "No data",
        _ => "Unknown",
    };
    /// <summary>0 ok, 1 warning, 2 bad – for the row color</summary>
    public int Level => !IsBad ? 1 : Impact == Impact.None ? 1 : 2;
    public string ToolTip => What + (Hint is null ? "" : "\n\n" + Hint);
}
