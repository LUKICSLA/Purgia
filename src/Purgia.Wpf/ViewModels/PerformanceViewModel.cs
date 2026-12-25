using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Windows.Input;
using Purgia.Core.SystemTools;
using Purgia.Core.Util;
using Purgia.Wpf.Mvvm;
using Purgia.Wpf.Services;

namespace Purgia.Wpf.ViewModels;

public sealed class BackgroundAppRowVm(BackgroundApp app, SleepingApp? record) : ObservableObject
{
    public BackgroundApp App { get; } = app;
    public SleepingApp? Record { get; set; } = record;
    public string Name => App.Name;
    public bool Sleeping => Record is not null;
    public bool Protected => App.Protected;
    public string StartsText
    {
        get
        {
            var parts = new List<string>();
            if (App.Startup > 0) parts.Add($"{App.Startup} at sign-in");
            if (App.Tasks > 0) parts.Add($"{App.Tasks} {(App.Tasks == 1 ? "task" : "tasks")}");
            if (App.Services > 0) parts.Add($"{App.Services} {(App.Services == 1 ? "service" : "services")}");
            return parts.Count == 0 ? (Sleeping ? "nothing - asleep" : "") : string.Join(", ", parts);
        }
    }
    public long Memory => App.Memory;
    public int Processes => App.Items.Count(i => i.Kind == BackgroundKind.Process);
    public string State => Sleeping
        ? $"Asleep since {Record!.SinceUtc.ToLocalTime():d MMM}" + (AppSleep.NeedsSleep(App, Record) ? " - switched something on again" : "")
        : Protected ? "Kept awake (security or hardware)" : App.Running ? "Running" : "Starts by itself";
    public string Details => string.Join("\n", App.Items.Where(i => i.Kind != BackgroundKind.Process || i.Memory > 0)
        .OrderBy(i => i.Kind).Select(i => $"{KindText(i.Kind)}: {i.Name}" + (i.Kind == BackgroundKind.Process ? $" ({ByteSize.Format(i.Memory)})" : i.Active ? "" : " (off)")));

    private static string KindText(BackgroundKind k) => k switch
    {
        BackgroundKind.Startup => "Sign-in",
        BackgroundKind.Task => "Task",
        BackgroundKind.Service => "Service",
        _ => "Process",
    };

    public void Refresh()
    {
        foreach (var n in new[] { nameof(Sleeping), nameof(State), nameof(StartsText) }) OnPropertyChanged(n);
    }
}

/// <summary>Performance optimizer: background apps go to sleep until you open them yourself</summary>
public sealed class PerformanceViewModel : PageViewModel
{
    private string _summary = "Click Scan - Purgia lists apps that start by themselves or keep running in the background.";
    private BackgroundAppRowVm? _selected;
    private bool _includeServices = true;
    private bool _closeNow = true;
    private volatile string _live = "";

    public PerformanceViewModel()
    {
        ScanCommand = new AsyncCommand(ScanAsync, () => IsIdle);
        SleepCommand = new AsyncCommand(SleepAsync, () => IsIdle && Selected is { Sleeping: false, Protected: false } s && (s.App.HasWork || s.App.Running));
        WakeCommand = new AsyncCommand(WakeAsync, () => IsIdle && Selected is { Sleeping: true });
        TaskManagerCommand = new RelayCommand(() =>
        {
            Dialogs.Open("taskmgr.exe");
        });
    }

    public override string Title => "Performance";
    public override string Glyph => "\uE945"; // lightning bolt
    public override bool FinishBeforeClosing => true; // switches back on what is already off

    public ObservableCollection<BackgroundAppRowVm> Apps { get; } = new();
    public BackgroundAppRowVm? Selected { get => _selected; set { if (SetProperty(ref _selected, value)) CommandManager.InvalidateRequerySuggested(); } }
    public string Summary { get => _summary; private set => SetProperty(ref _summary, value); }
    public bool IncludeServices { get => _includeServices; set => SetProperty(ref _includeServices, value); }
    public bool CloseNow { get => _closeNow; set => SetProperty(ref _closeNow, value); }
    public ICommand ScanCommand { get; }
    public ICommand SleepCommand { get; }
    public ICommand WakeCommand { get; }
    public ICommand TaskManagerCommand { get; }

    private async Task ScanAsync()
    {
        Apps.Clear();
        await RunBusyAsync("Looking for background apps...", async ct =>
        {
            var apps = await AppSleep.ListAsync(App.Settings.SleepingApps, ct);
            foreach (var a in apps)
                Apps.Add(new BackgroundAppRowVm(a, App.Settings.SleepingApps.FirstOrDefault(s => s.Key.Equals(a.Key, StringComparison.OrdinalIgnoreCase))));
            // sleeping apps that start nothing and do not run are still listed so they can be woken
            foreach (var s in App.Settings.SleepingApps.Where(s => !apps.Any(a => a.Key.Equals(s.Key, StringComparison.OrdinalIgnoreCase))))
                Apps.Add(new BackgroundAppRowVm(new BackgroundApp { Key = s.Key, Name = s.Name, Sleeping = true }, s));
            UpdateSummary();
            StatusText = "Scan finished.";
        });
    }

    private void UpdateSummary()
    {
        int awake = Apps.Count(a => !a.Sleeping && !a.Protected);
        long mem = Apps.Where(a => !a.Sleeping && !a.Protected).Sum(a => a.Memory);
        int asleep = Apps.Count(a => a.Sleeping);
        Summary = $"{awake} {(awake == 1 ? "app starts" : "apps start")} by itself or runs in the background ({ByteSize.Format(mem)} of memory now)" +
                  (asleep > 0 ? $", {asleep} asleep." : ".") +
                  (Admin.IsElevated ? "" : " Services and entries for all users need administrator rights.");
    }

    private async Task SleepAsync()
    {
        if (Selected is not { } row) return;
        var a = row.App;
        if (!Dialogs.Confirm($"Put {a.Name} to sleep?\n\n" +
                             "Its startup entries and scheduled tasks are switched off" + (IncludeServices ? " and its services start only when needed" : "") +
                             (CloseNow && a.Running ? ", and its windows are closed now" : "") + ".\n\n" +
                             "Nothing is uninstalled or deleted. The app still works when you open it yourself; it just stops starting with Windows and running in the background. " +
                             "Notifications, sync or automatic updates of the app stop while it sleeps. \"Wake up\" brings everything back exactly as it was.", "Put app to sleep"))
            return;

        SleepingApp? record = null;
        bool cancelled = false;
        var stillRunning = new List<BackgroundItem>();
        await RunBusyAsync($"Putting {a.Name} to sleep...", async ct =>
        {
            // saved before each item is switched off: if Purgia ends in the middle, Wake up can still bring the app back
            record = await AppSleep.SleepAsync(a, IncludeServices, stopServices: CloseNow, l => { _live = l; LiveLog.Info(l); }, ct, SaveRecord);
            if (ct.IsCancellationRequested)
            {
                // cancelled = as if it was never started; what cannot be switched on again stays in the record for Wake up
                cancelled = true;
                _live = "Switching everything back on";
                if (await AppSleep.WakeAsync(record, l => LiveLog.Info(l), CancellationToken.None) == record.Changes.Count)
                {
                    RemoveRecord(record.Key);
                    record = null;
                }
                else SaveRecord(record);
                throw new OperationCanceledException(ct);
            }
            SaveRecord(record);
            if (CloseNow && a.Running)
            {
                var names = a.Items.Where(i => i.Kind == BackgroundKind.Process).Select(i => Path.GetFileNameWithoutExtension(i.Name)).ToList();
                var left = await Task.Run(() => AppCloser.CloseGracefully(names, TimeSpan.FromSeconds(8), ct), ct);
                if (left.Count > 0) _live = $"Still running: {string.Join(", ", left)}";
                stillRunning = a.Items.Where(i => i.Kind == BackgroundKind.Process && IsAlive(i)).ToList();
            }
        }, () => _live);
        if (record is null) return;

        row.Record = record;
        row.Refresh();
        UpdateSummary();
        StatusText = $"{a.Name} is asleep ({record.Changes.Count} {(record.Changes.Count == 1 ? "item" : "items")} switched off).";
        if (cancelled) StatusText = $"Cancelled, but not everything of {a.Name} could be switched on again. Wake up tries it once more.";
        else if (record.Changes.Count == 0)
            Dialogs.Info($"Nothing of {a.Name} could be switched off." + (Admin.IsElevated ? "" : " Its entries probably need administrator rights - restart Purgia as administrator."));
        else if (CloseNow && stillRunning.Count > 0 && Dialogs.Confirm(
                     $"{a.Name} is asleep. Some of its processes have no window and keep running until the next restart:\n\n{string.Join(", ", stillRunning.Select(i => i.Name).Distinct(StringComparer.OrdinalIgnoreCase))}\n\n" +
                     "End them now? Unsaved work in these processes is lost.", "End background processes"))
            EndProcesses(a, stillRunning);
    }

    private static void SaveRecord(SleepingApp record)
    {
        App.Settings.SleepingApps.RemoveAll(s => s.Key.Equals(record.Key, StringComparison.OrdinalIgnoreCase));
        App.Settings.SleepingApps.Add(record);
        App.SaveSettings();
    }

    private static void RemoveRecord(string key)
    {
        App.Settings.SleepingApps.RemoveAll(s => s.Key.Equals(key, StringComparison.OrdinalIgnoreCase));
        App.SaveSettings();
    }

    /// <summary>The PID still belongs to the same program (PIDs are reused)</summary>
    private static bool IsAlive(BackgroundItem item) => Open(item) is { } p && Release(p);

    private static bool Release(Process p) { p.Dispose(); return true; }

    private static Process? Open(BackgroundItem item)
    {
        if (!int.TryParse(item.Id, out var pid)) return null;
        try
        {
            var p = Process.GetProcessById(pid);
            if (!p.HasExited && string.Equals(p.MainModule?.FileName, item.Exe, StringComparison.OrdinalIgnoreCase)) return p;
            p.Dispose();
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException) { }
        return null;
    }

    private void EndProcesses(BackgroundApp a, List<BackgroundItem> items)
    {
        int ended = 0;
        foreach (var item in items)
        {
            using var p = Open(item);
            if (p is null) continue;
            try { p.Kill(); ended++; }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException) { }
        }
        Log.Write($"SLEEP {a.Name}: ended {ended} processes");
        StatusText += $" Ended {ended} background {(ended == 1 ? "process" : "processes")}.";
    }

    private async Task WakeAsync()
    {
        if (Selected is not { Record: { } record } row) return;
        int restored = 0;
        bool finished = false;
        await RunBusyAsync($"Waking {record.Name} up...", async ct =>
        {
            restored = await AppSleep.WakeAsync(record, l => { _live = l; LiveLog.Info(l); }, ct);
            finished = true;
        }, () => _live);
        if (!finished) return; // cancelled: the record stays, Wake up can be used again
        if (restored < record.Changes.Count &&
            !Dialogs.Confirm($"Only {restored} of {record.Changes.Count} items could be restored" +
                             (Admin.IsElevated ? "." : " - the rest need administrator rights.") + "\n\nForget the sleep record anyway?", "Wake up"))
            return;
        RemoveRecord(record.Key);
        row.Record = null;
        row.Refresh();
        UpdateSummary();
        StatusText = $"{record.Name} is awake again - it starts with Windows as before.";
    }
}
