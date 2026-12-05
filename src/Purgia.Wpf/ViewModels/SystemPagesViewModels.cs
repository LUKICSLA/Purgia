using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows.Data;
using System.Windows.Input;
using Purgia.Core.SystemTools;
using Purgia.Core.Util;
using Purgia.Wpf.Mvvm;
using Purgia.Wpf.Services;

namespace Purgia.Wpf.ViewModels;

// ======================================================================== Startup

public sealed class StartupRowVm : ObservableObject
{
    private static readonly bool Elevated = Admin.IsElevated;

    public StartupRowVm(StartupItem item) => Item = item;

    public StartupItem Item { get; }
    public string Name => Item.Name;
    public string Publisher => string.IsNullOrEmpty(Item.Publisher) ? "—" : Item.Publisher;
    public string SourceText => Item.SourceText;
    public string Command => Item.Command;
    public bool FileMissing => !Item.FileExists;
    public bool CanChange => !Item.RequiresAdmin || Elevated;
    public string StatusText => Item.Enabled ? "Enabled" : "Off";

    public bool IsEnabled
    {
        get => Item.Enabled;
        set
        {
            if (value == Item.Enabled) return;
            try
            {
                StartupManager.SetEnabled(Item, value);
            }
            catch (Exception ex)
            {
                Dialogs.Error($"The change failed: {ex.Message}" + (Item.RequiresAdmin ? "\n\nThis item requires administrator rights." : ""));
            }
            OnPropertyChanged();
            OnPropertyChanged(nameof(StatusText));
        }
    }
}

public sealed class StartupTaskRowVm : ObservableObject
{
    public StartupTaskRowVm(StartupTask task, Func<StartupTaskRowVm, Task> toggle)
    {
        Task = task;
        ToggleCommand = new AsyncCommand(() => toggle(this));
    }

    public StartupTask Task { get; }
    public string Name => Task.Name;
    public string Location => Task.Path;
    public string Author => string.IsNullOrEmpty(Task.Author) ? "—" : Task.Author;
    public string Command => Task.Command;
    public string TriggerText => Task.TriggerText;
    public bool IsEnabled => Task.Enabled;
    public ICommand ToggleCommand { get; }

    public void Refresh() => OnPropertyChanged(nameof(IsEnabled));
}

public sealed class StartupViewModel : PageViewModel
{
    private bool _tasksLoaded;
    private string _tasksSummary = "";
    private StartupRowVm? _selected;
    private string _summary = "";

    public StartupViewModel()
    {
        RefreshCommand = new RelayCommand(Load, () => IsIdle);
        ShowInExplorerCommand = new RelayCommand(o =>
        {
            if ((o as StartupRowVm ?? Selected) is { Item.FilePath: { } p }) Dialogs.ShowInExplorer(p);
        });
        OpenStartupFolderCommand = new RelayCommand(() => Dialogs.OpenFolder(Environment.GetFolderPath(Environment.SpecialFolder.Startup)));
        OpenTaskManagerCommand = new RelayCommand(() =>
        {
            try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("taskmgr.exe", "/0 /startup") { UseShellExecute = true }); }
            catch (Exception ex) { Dialogs.Error(ex.Message); }
        });
    }

    public override string Title => "Startup";

    // ------------------------------------------------------------------ boot time
    private bool _bootLoaded;
    private string _bootSummary = "Windows measures every boot. Purgia reads that log and shows how long the PC starts and which programs, drivers and services slow it down.";
    public ObservableCollection<BootRecord> Boots { get; } = new();
    public ObservableCollection<BootSlowdown> Slowdowns { get; } = new();
    public string BootSummary { get => _bootSummary; private set => SetProperty(ref _bootSummary, value); }
    public ICommand LoadBootCommand => _loadBoot ??= new AsyncCommand(LoadBootAsync, () => IsIdle);
    private ICommand? _loadBoot;

    private async Task LoadBootAsync()
    {
        _bootLoaded = true;
        await RunBusyAsync("Reading the boot performance log…", async ct =>
        {
            LiveLog.Section("Boot time (Diagnostics-Performance log)");
            var r = await BootPerformance.QueryAsync(ct);
            Boots.Clear();
            Slowdowns.Clear();
            foreach (var b in r.Boots.Take(20)) Boots.Add(b);
            foreach (var x in r.Slowdowns.Take(30)) Slowdowns.Add(x);
            if (r.Error is not null) { BootSummary = r.Error; LiveLog.Warn(r.Error); return; }
            if (r.Boots.Count == 0) { BootSummary = "Windows has not recorded any boot yet (the log is empty or turned off)."; return; }
            var last = r.Boots[0];
            double avg = r.Boots.Take(10).Average(b => b.BootSeconds);
            BootSummary = $"Last boot took {last.BootSeconds:N1} s (until the desktop {last.MainPathSeconds:N1} s, then {last.PostBootSeconds:N1} s until the PC was ready) · " +
                          $"average of the last {Math.Min(10, r.Boots.Count)} boots {avg:N1} s." +
                          (r.Slowdowns.Count > 0 ? $" Windows reported {r.Slowdowns.Count} programs, drivers or services that slowed it down." : " No slowdowns were reported.");
            LiveLog.Done(BootSummary);
        });
    }

    /// <summary>First open of the Boot time tab</summary>
    public void EnsureBootLoaded()
    {
        if (!_bootLoaded && LoadBootCommand.CanExecute(null)) LoadBootCommand.Execute(null);
    }
    public override string Glyph => "";

    public ObservableCollection<StartupRowVm> Items { get; } = new();
    public ObservableCollection<StartupTaskRowVm> Tasks { get; } = new();
    public string TasksSummary { get => _tasksSummary; private set => SetProperty(ref _tasksSummary, value); }
    public ICommand RefreshTasksCommand => _refreshTasks ??= new AsyncCommand(LoadTasksAsync, () => IsIdle);
    private ICommand? _refreshTasks;
    public StartupRowVm? Selected { get => _selected; set => SetProperty(ref _selected, value); }
    public string Summary { get => _summary; private set => SetProperty(ref _summary, value); }
    public bool IsElevated { get; } = Admin.IsElevated;

    public ICommand RefreshCommand { get; }
    public ICommand ShowInExplorerCommand { get; }
    public ICommand OpenStartupFolderCommand { get; }
    public ICommand OpenTaskManagerCommand { get; }

    public override void OnActivated()
    {
        Load();
        if (!_tasksLoaded && RefreshTasksCommand.CanExecute(null))
        {
            _tasksLoaded = true;
            RefreshTasksCommand.Execute(null);
        }
    }

    private async Task LoadTasksAsync()
    {
        await RunBusyAsync("Loading scheduled tasks…", async ct =>
        {
            LiveLog.Section("Scheduled tasks at sign-in / startup");
            var list = await StartupTasks.ListAsync(ct);
            Tasks.Clear();
            foreach (var t in list) Tasks.Add(new StartupTaskRowVm(t, ToggleTaskAsync));
            TasksSummary = $"{list.Count} tasks · enabled {list.Count(t => t.Enabled)} (Microsoft system tasks are not shown)";
            LiveLog.Done(TasksSummary);
            StatusText = "";
        });
    }

    private async Task ToggleTaskAsync(StartupTaskRowVm row)
    {
        bool target = !row.Task.Enabled;
        (bool Ok, string Error) r = default;
        await RunBusyAsync(target ? "Enabling task…" : "Disabling task…", async ct =>
        {
            r = await StartupTasks.SetEnabledAsync(row.Task, target, ct);
            StatusText = r.Ok ? $"{row.Name}: {(target ? "enabled" : "disabled")}" : "The change failed.";
        });
        row.Refresh();
        if (!r.Ok)
            Dialogs.Error($"The task “{row.Name}” could not be changed." + (IsElevated ? "" : "\n\nMost tasks require running Purgia as administrator.") +
                          (string.IsNullOrWhiteSpace(r.Error) ? "" : "\n\n" + r.Error));
    }

    private void Load()
    {
        Items.Clear();
        foreach (var i in StartupManager.List()) Items.Add(new StartupRowVm(i));
        int on = Items.Count(i => i.IsEnabled);
        int missing = Items.Count(i => i.FileMissing);
        Summary = $"{Items.Count} items · enabled {on}" + (missing > 0 ? $" · {missing} point to a missing file (clean them up in Registry)" : "");
        StatusText = "";
    }
}

// ======================================================================== Applications

public sealed class AppRowVm
{
    public AppRowVm(InstalledApp app) => App = app;
    public InstalledApp App { get; }
    public string Name => App.Name;
    public string Publisher => App.Publisher;
    public string Version => App.Version;
    public DateTime? InstallDate => App.InstallDate;
    public string InstallDateText => App.InstallDate?.ToString("d MMM yyyy") ?? "";
    public long Size => App.SizeBytes;
    public string SizeText => App.SizeBytes > 0 ? ByteSize.Format(App.SizeBytes) : "";
    public string Scope => App.PerUser ? "user" : App.Is32Bit ? "all users (32-bit)" : "all users";
}

public sealed class AppsViewModel : PageViewModel
{
    private string _search = "";
    private AppRowVm? _selected;
    private string _summary = "";

    public AppsViewModel()
    {
        View = CollectionViewSource.GetDefaultView(Items);
        View.Filter = o => o is AppRowVm a && Matches(a);
        RefreshCommand = new RelayCommand(Load, () => IsIdle);
        UninstallCommand = new RelayCommand(Uninstall, () => Selected is not null);
        ShowLocationCommand = new RelayCommand(() =>
        {
            if (Selected?.App.InstallLocation is { Length: > 0 } p && Directory.Exists(p)) Dialogs.OpenFolder(p);
            else Dialogs.Info("The program does not specify an installation folder.");
        }, () => Selected is not null);
        OpenWindowsAppsCommand = new RelayCommand(() =>
        {
            try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("ms-settings:appsfeatures") { UseShellExecute = true }); }
            catch (Exception ex) { Dialogs.Error(ex.Message); }
        });
    }

    public override string Title => "Applications";
    public override string Glyph => "";

    public ObservableCollection<AppRowVm> Items { get; } = new();
    public ICollectionView View { get; }

    public string Search
    {
        get => _search;
        set { if (SetProperty(ref _search, value)) { View.Refresh(); UpdateSummary(); } }
    }

    public AppRowVm? Selected { get => _selected; set => SetProperty(ref _selected, value); }
    public string Summary { get => _summary; private set => SetProperty(ref _summary, value); }

    public ICommand RefreshCommand { get; }
    public ICommand UninstallCommand { get; }
    public ICommand ShowLocationCommand { get; }
    public ICommand OpenWindowsAppsCommand { get; }

    /// <summary>Refresh when returning to the page</summary>
    public override void OnActivated() => Load();

    private bool Matches(AppRowVm a) =>
        string.IsNullOrWhiteSpace(_search) ||
        a.Name.Contains(_search, StringComparison.CurrentCultureIgnoreCase) ||
        a.Publisher.Contains(_search, StringComparison.CurrentCultureIgnoreCase);

    private void Load()
    {
        var keep = Selected?.Name;
        Items.Clear();
        foreach (var a in InstalledApps.List()) Items.Add(new AppRowVm(a));
        Selected = Items.FirstOrDefault(i => i.Name == keep);
        UpdateSummary();
    }

    private void UpdateSummary()
    {
        var visible = Items.Where(Matches).ToList();
        Summary = $"{visible.Count} programs · {ByteSize.Format(visible.Sum(a => a.Size))} in total (as reported by installers)";
    }

    private void Uninstall()
    {
        if (Selected is not { } a) return;
        if (!Dialogs.Confirm($"Start uninstalling “{a.Name}”?\n\nThe program's uninstaller will open. When it finishes, click Refresh.", "Uninstall"))
            return;
        try
        {
            InstalledApps.Uninstall(a.App);
            StatusText = $"Uninstaller started: {a.Name}";
        }
        catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            StatusText = "Uninstall cancelled.";
        }
        catch (Exception ex)
        {
            Dialogs.Error($"The uninstaller could not be started: {ex.Message}\n\nTry it via Windows Settings → Apps.");
        }
    }
}

// ======================================================================== Disk health

public sealed class DiskHealthVm
{
    private static readonly bool Elevated = Admin.IsElevated;

    public DiskHealthVm(DiskHealthInfo d) => Info = d;
    public DiskHealthInfo Info { get; }

    public string Name => string.IsNullOrWhiteSpace(Info.Name) ? "Disk" : Info.Name;

    public string TypeText => string.Join(" · ", new[]
    {
        Info.MediaType switch { "SSD" => "SSD", "HDD" => "HDD", "SCM" => "SCM", _ => "" },
        Info.BusType, Info.Size > 0 ? ByteSize.Format(Info.Size) : "",
    }.Where(s => !string.IsNullOrWhiteSpace(s) && s != "Unspecified"));

    /// <summary>0 healthy, 1 warning, 2 unhealthy, 3 unknown</summary>
    public int Level => Info.HealthStatus switch
    {
        "Healthy" => Info.Wear >= 90 ? 1 : 0,
        "Warning" => 1,
        "Unhealthy" => 2,
        _ => 3,
    };

    public string LevelKey => Level switch { 0 => "ok", 1 => "warn", 2 => "bad", _ => "unknown" };

    public string HealthText => Level switch
    {
        0 => "Healthy",
        1 => "Warning",
        2 => "Unhealthy – back up your data",
        _ => "Unknown state",
    };

    public string TemperatureText => Info.Temperature is { } t and > 0
        ? $"{t} °C" + (Info.TemperatureMax is { } m and > 0 ? $" (max. {m} °C)" : "")
        : "—";

    public bool HasWear => Info.Wear is not null;
    public double WearShare => Math.Clamp((Info.Wear ?? 0) / 100.0, 0, 1);
    public string WearText => Info.Wear is { } w ? $"{w} % of rated life used" : "—";

    public string PowerOnText => Info.PowerOnHours is { } h and > 0
        ? $"{h:N0} h (≈ {h / 24.0 / 365.0:0.0} years)"
        : "—";

    public string ErrorsText => Info.ReadErrors is null && Info.WriteErrors is null
        ? "—"
        : $"read {Info.ReadErrors ?? 0:N0} · write {Info.WriteErrors ?? 0:N0}";

    public string? Note => Info.HasCounters ? null
        : Elevated ? "The disk does not provide detailed data (temperature, wear)."
        : "Temperature, wear and power-on hours are shown after running Purgia as administrator.";
}

public sealed class HealthViewModel : PageViewModel
{
    private bool _loaded;

    public HealthViewModel()
    {
        RefreshCommand = new AsyncCommand(LoadAsync, () => IsIdle);
        BenchmarkDrives = DriveInfo.GetDrives()
            .Where(d => { try { return d.IsReady && d.DriveType is DriveType.Fixed or DriveType.Removable; } catch { return false; } })
            .Select(d => d.Name[..2]).ToList();
        _benchDrive = BenchmarkDrives.FirstOrDefault() ?? "C:";
        BenchmarkCommand = new AsyncCommand(BenchmarkAsync, () => IsIdle && BenchmarkDrives.Count > 0);
    }

    // ------------------------------------------------------------------ speed test
    private string _benchDrive;
    private string _benchSize = "1 GB";
    private string _benchResult = "Measures how fast the drive really reads and writes – useful to spot a slow USB port, a failing disk or a drive that is not running at its rated speed.";
    private string _benchVerdict = "";
    private readonly BenchmarkProgress _benchProgress = new();
    public List<string> BenchmarkDrives { get; }
    public string BenchmarkDrive { get => _benchDrive; set => SetProperty(ref _benchDrive, value); }
    public IEnumerable<string> BenchmarkSizes { get; } = new[] { "256 MB", "1 GB", "4 GB" };
    public string BenchmarkSize { get => _benchSize; set => SetProperty(ref _benchSize, value); }
    public string BenchmarkResult { get => _benchResult; private set => SetProperty(ref _benchResult, value); }
    public string BenchmarkVerdict { get => _benchVerdict; private set => SetProperty(ref _benchVerdict, value); }
    public ICommand BenchmarkCommand { get; }

    private async Task BenchmarkAsync()
    {
        var drive = _benchDrive;
        long bytes = _benchSize switch { "256 MB" => 256L << 20, "4 GB" => 4L << 30, _ => 1L << 30 };
        long free;
        try { free = new DriveInfo(drive).AvailableFreeSpace; } catch (Exception ex) { Dialogs.Error(ex.Message); return; }
        if (free < bytes + (512L << 20)) { Dialogs.Error($"Not enough free space on {drive} for the test file ({_benchSize})."); return; }
        // root of the system drive needs admin - use temp
        string folder = drive + "\\";
        var temp = Path.GetTempPath();
        if (temp.StartsWith(drive, StringComparison.OrdinalIgnoreCase)) folder = temp;
        BenchmarkVerdict = "";
        await RunBusyAsync($"Speed test of {drive}…", async ct =>
        {
            var r = await Task.Run(() => DiskBenchmark.Run(folder, bytes, _benchProgress, ct), ct);
            BenchmarkResult = $"Sequential read {r.SeqReadMBps:N0} MB/s  ·  sequential write {r.SeqWriteMBps:N0} MB/s  ·  " +
                              $"random 4 KB read {r.RandomReadIops:N0} IOPS ({r.RandomReadMBps:N1} MB/s)" +
                              (r.Uncached ? "" : "\nThe file system does not allow uncached access – the results may include the Windows cache.");
            BenchmarkVerdict = r.Verdict;
            StatusText = $"{drive}: {r.Verdict}";
        }, () => _benchProgress.Phase, () => _benchProgress.Fraction);
    }

    public override string Title => "Disk health";
    public override string Glyph => "";

    public ObservableCollection<DiskHealthVm> Disks { get; } = new();
    public ICommand RefreshCommand { get; }

    public override void OnActivated()
    {
        if (_loaded) return;
        _loaded = true;
        if (RefreshCommand.CanExecute(null)) RefreshCommand.Execute(null);
    }

    private async Task LoadAsync()
    {
        await RunBusyAsync("Reading disk health…", async ct =>
        {
            LiveLog.Section("Disk health (Get-PhysicalDisk)");
            var list = await DiskHealth.QueryAsync(ct);
            Disks.Clear();
            foreach (var d in list)
            {
                var vm = new DiskHealthVm(d);
                Disks.Add(vm);
                LiveLog.Add(vm.Level == 0 ? LiveKind.Done : vm.Level == 3 ? LiveKind.Info : LiveKind.Warning,
                    $"{vm.Name}: {vm.HealthText}" + (d.Temperature is { } t and > 0 ? $", {t} °C" : ""));
            }
            StatusText = list.Count == 0 ? "Could not read disk data." : $"Disks loaded: {list.Count}";
        });
    }
}
