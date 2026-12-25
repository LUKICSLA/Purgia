using System.Collections.ObjectModel;
using System.Windows.Input;
using Purgia.Core.SystemTools;
using Purgia.Core.Util;
using Purgia.Wpf.Mvvm;
using Purgia.Wpf.Services;

namespace Purgia.Wpf.ViewModels;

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
                if (!value) ActivityStore.Count(ActivityCounter.StartupDisabled);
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
    public StartupTaskRowVm(StartupTask task, Func<StartupTaskRowVm, Task> toggle, Func<bool> canToggle)
    {
        Task = task;
        ToggleCommand = new AsyncCommand(() => toggle(this), canToggle);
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
            Dialogs.Open("taskmgr.exe", "/0 /startup");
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
            foreach (var t in list) Tasks.Add(new StartupTaskRowVm(t, ToggleTaskAsync, () => IsIdle));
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
            if (r.Ok && !target) ActivityStore.Count(ActivityCounter.StartupDisabled);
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
