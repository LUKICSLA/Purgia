using System.Windows.Threading;
using Purgia.Core.Cleaning;
using Purgia.Core.Util;
using WinForms = System.Windows.Forms;

namespace Purgia.Wpf.Services;

/// <summary>Tray monitor: low space, junk and browser cache (--tray)</summary>
public sealed class TrayMonitor : IDisposable
{
    public const string MutexName = @"Local\Purgia.Tray";
    public const string ExitEventName = @"Local\Purgia.Tray.Exit";

    private enum PendingAction { None, Check, Cleaner, OpenApp, Disks }

    private readonly WinForms.NotifyIcon _icon;
    private readonly DispatcherTimer _slowTimer;
    private readonly DispatcherTimer _browserTimer;
    private readonly Dictionary<string, DateTime> _lowSpaceNotified = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, bool> _browserRunning = new();
    private readonly Action<Action<ViewModels.MainViewModel>?> _openUi;
    private DateTime _lastJunkCheck = DateTime.UtcNow.AddHours(-5.8); // first check ~10 min after start
    private DateTime _lastJunkNotify = DateTime.MinValue;
    private DateTime _lastUpdateCheck = DateTime.MinValue;
    private PendingAction _pending;
    private bool _junkCheckRunning;

    public TrayMonitor(Action<Action<ViewModels.MainViewModel>?> openUi)
    {
        _openUi = openUi;
        _icon = new WinForms.NotifyIcon
        {
            Text = "Purgia – disk monitoring",
            Icon = LoadIcon(),
            Visible = true,
            ContextMenuStrip = BuildMenu(),
        };
        _icon.DoubleClick += (_, _) => _openUi(null);
        _icon.BalloonTipClicked += (_, _) => OnBalloonClicked();

        _slowTimer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(15) };
        _slowTimer.Tick += (_, _) => { App.ReloadSettings(); App.RecordFreeSpace(); CheckLowSpace(); _ = CheckJunkAsync(); _ = KeepAppsAsleepAsync(); _ = CheckAppUpdateAsync(); _ = CheckDisksAsync(); };
        _slowTimer.Start();

        _browserTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(20) };
        _browserTimer.Tick += (_, _) => CheckBrowsers();
        _browserTimer.Start();

        Log.Write("MONITOR started");
        CheckLowSpace();
    }

    /// <summary>One notification from a process without a window (automatic cleanup); returns when it was shown</summary>
    public static void ShowOnce(string title, string text)
    {
        try
        {
            using var icon = new WinForms.NotifyIcon { Text = "Purgia", Icon = LoadIcon(), Visible = true };
            icon.ShowBalloonTip(8_000, title, text, WinForms.ToolTipIcon.Info);
            var frame = new DispatcherFrame(); // Windows drops the notification together with the icon
            var end = new DispatcherTimer { Interval = TimeSpan.FromSeconds(8) };
            end.Tick += (_, _) => { end.Stop(); frame.Continue = false; };
            end.Start();
            Dispatcher.PushFrame(frame);
            icon.Visible = false;
        }
        catch (Exception ex) { Log.Write("NOTIFY " + ex.Message); }
    }

    private static System.Drawing.Icon LoadIcon()
    {
        try
        {
            if (Environment.ProcessPath is { } exe && System.Drawing.Icon.ExtractAssociatedIcon(exe) is { } ico) return ico;
        }
        catch { }
        return System.Drawing.SystemIcons.Application;
    }

    private WinForms.ContextMenuStrip BuildMenu()
    {
        var menu = new WinForms.ContextMenuStrip();
        menu.Items.Add("Open Purgia", null, (_, _) => _openUi(null));
        menu.Items.Add("Check this PC", null, (_, _) => _openUi(vm =>
        {
            vm.Navigate(vm.Dashboard);
            if (vm.Dashboard.CheckCommand.CanExecute(null)) vm.Dashboard.CheckCommand.Execute(null);
        }));
        menu.Items.Add("Clean now…", null, (_, _) => _openUi(OpenCleaner));
        menu.Items.Add(new WinForms.ToolStripSeparator());
        menu.Items.Add("Stop monitoring", null, (_, _) => System.Windows.Application.Current.Dispatcher.BeginInvoke(App.StopThisMonitor));
        return menu;
    }

    private static void OpenCleaner(ViewModels.MainViewModel vm)
    {
        vm.Navigate(vm.Cleaner);
        if (vm.Cleaner.AnalyzeCommand.CanExecute(null)) vm.Cleaner.AnalyzeCommand.Execute(null);
    }

    private void Notify(string title, string text, PendingAction action, WinForms.ToolTipIcon icon = WinForms.ToolTipIcon.Info)
    {
        _pending = action;
        _icon.ShowBalloonTip(10_000, title, text, icon);
        LiveLog.Info($"{title}: {text}");
    }

    private void OnBalloonClicked()
    {
        var action = _pending;
        _pending = PendingAction.None;
        switch (action)
        {
            case PendingAction.Check:
                _openUi(vm =>
                {
                    vm.Navigate(vm.Dashboard);
                    if (vm.Dashboard.CheckCommand.CanExecute(null)) vm.Dashboard.CheckCommand.Execute(null);
                });
                break;
            case PendingAction.Cleaner:
                _openUi(OpenCleaner);
                break;
            case PendingAction.Disks:
                _openUi(vm => vm.Navigate(vm.Health));
                break;
            case PendingAction.OpenApp:
                _openUi(null); // the update bar is shown once the window opens
                break;
        }
    }

    // ------------------------------------------------------------------ low disk space

    private DateTime _lastLowSpaceClean = DateTime.MinValue;
    private bool _lowSpaceCleaning;

    private void CheckLowSpace()
    {
        long limit = Math.Max(1, App.Settings.MonitorLowSpaceGb) * 1024L * 1024 * 1024;
        var systemDrive = Path.GetPathRoot(Environment.GetFolderPath(Environment.SpecialFolder.Windows)) ?? "C:\\";
        foreach (var d in DriveInfo.GetDrives())
        {
            try
            {
                if (d.DriveType != DriveType.Fixed || !d.IsReady || d.AvailableFreeSpace >= limit) continue;
                // caches and temporary files live on the system drive - cleaning helps only there
                if (App.Settings.MonitorAutoCleanLowSpace && d.Name.Equals(systemDrive, StringComparison.OrdinalIgnoreCase)
                    && !_lowSpaceCleaning && DateTime.UtcNow - _lastLowSpaceClean > TimeSpan.FromHours(6))
                {
                    _ = CleanLowSpaceAsync(d.Name, limit);
                    continue;
                }
                if (_lowSpaceNotified.TryGetValue(d.Name, out var last) && DateTime.UtcNow - last < TimeSpan.FromHours(12)) continue;
                _lowSpaceNotified[d.Name] = DateTime.UtcNow;
                Notify($"Drive {d.Name.TrimEnd('\\')} is running out of space",
                    $"Only {ByteSize.Format(d.AvailableFreeSpace)} left. Click to see what can be freed.",
                    PendingAction.Check, WinForms.ToolTipIcon.Warning);
            }
            catch { }
        }
    }

    /// <summary>Runs the automatic cleanup and reports how much it freed</summary>
    private async Task CleanLowSpaceAsync(string drive, long limit)
    {
        _lowSpaceCleaning = true;
        _lastLowSpaceClean = DateTime.UtcNow;
        try
        {
            App.ReloadSettings(); // exclusions may have been added since the last look
            var r = await Task.Run(() => Purgia.Core.SystemTools.AutoClean.RunNow(App.Settings, Purgia.Core.SystemTools.AutoCleanTrigger.LowSpace, CancellationToken.None));
            App.AddStats(r.Freed, r.Files);
            long free = new DriveInfo(drive).AvailableFreeSpace;
            Log.Write($"LOW SPACE auto-clean {drive}: freed {r.Freed} B");
            Log.Flush();
            _lowSpaceNotified[drive] = DateTime.UtcNow;
            Notify($"Drive {drive.TrimEnd('\\')} was low on space",
                $"Purgia cleaned cache and temporary files and freed {ByteSize.Format(r.Freed)}. Free now: {ByteSize.Format(free)}." +
                (free < limit ? " It is still low – click to see what else can be freed." : ""),
                free < limit ? PendingAction.Check : PendingAction.None, free < limit ? WinForms.ToolTipIcon.Warning : WinForms.ToolTipIcon.Info);
        }
        catch (Exception ex) { Log.Write("ERROR low space auto-clean: " + ex.Message); }
        finally { _lowSpaceCleaning = false; }
    }

    // ------------------------------------------------------------------ sleeping apps

    private DateTime _lastSleepCheck = DateTime.MinValue;
    private bool _sleepCheckRunning;

    /// <summary>Apps often switch their startup entries back on after an update - put them to sleep again</summary>
    private async Task KeepAppsAsleepAsync()
    {
        if (!App.Settings.MonitorKeepAppsAsleep || App.Settings.SleepingApps.Count == 0) return;
        if (_sleepCheckRunning || DateTime.UtcNow - _lastSleepCheck < TimeSpan.FromHours(1)) return;
        _sleepCheckRunning = true;
        _lastSleepCheck = DateTime.UtcNow;
        try
        {
            var apps = App.Settings.SleepingApps;
            int before = apps.Sum(a => a.Changes.Count);
            int again = await Purgia.Core.SystemTools.AppSleep.KeepAsleepAsync(apps, CancellationToken.None);
            if (again > 0)
            {
                if (apps.Sum(a => a.Changes.Count) != before)
                {
                    // the settings may have been loaded again meanwhile; apps woken up since then stay awake
                    var now = App.Settings.SleepingApps;
                    for (int i = 0; i < now.Count; i++) now[i] = apps.FirstOrDefault(a => a.Key == now[i].Key) ?? now[i];
                    App.SaveSettings();
                }
                Log.Write($"KEEP ASLEEP: {again} items switched off again");
                Log.Flush();
            }
        }
        catch (Exception ex) { Log.Write("ERROR keep asleep: " + ex.Message); }
        finally { _sleepCheckRunning = false; }
    }

    // ------------------------------------------------------------------ accumulated junk files

    private async Task CheckJunkAsync()
    {
        if (_junkCheckRunning || DateTime.UtcNow - _lastJunkCheck < TimeSpan.FromHours(6)) return;
        _junkCheckRunning = true;
        _lastJunkCheck = DateTime.UtcNow;
        try
        {
            var opt = new CleanOptions { TempMinAgeHours = App.Settings.TempMinAgeHours, Exclusions = App.Settings.Exclusions.ToList(), TotalsOnly = true };
            long bytes = await Task.Run(() =>
                CategoryCatalog.Build(App.Settings.CustomRules)
                    .Where(c => c.Kind == CategoryKind.Files && c.DefaultEnabled)
                    .Sum(c => CleanEngine.Scan(c, opt).TotalBytes));
            long limit = Math.Max(1, App.Settings.MonitorJunkGb) * 1024L * 1024 * 1024;
            if (bytes >= limit && DateTime.UtcNow - _lastJunkNotify > TimeSpan.FromHours(24))
            {
                _lastJunkNotify = DateTime.UtcNow;
                Notify("Junk files have piled up",
                    $"Cache and temporary files take {ByteSize.Format(bytes)}. Click to clean up.", PendingAction.Cleaner);
            }
        }
        catch (Exception ex) { Log.Write("ERROR monitor: " + ex.Message); }
        finally { _junkCheckRunning = false; }
    }

    // ------------------------------------------------------------------ disks getting worse

    private DateTime _lastDiskCheck = DateTime.MinValue;

    private async Task CheckDisksAsync()
    {
        if (!App.Settings.MonitorDisks || DateTime.UtcNow - _lastDiskCheck < TimeSpan.FromHours(24)) return;
        _lastDiskCheck = DateTime.UtcNow;
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(2));
            var disks = await Purgia.Core.SystemTools.DiskHealth.QueryAsync(cts.Token);
            var news = await Task.Run(() => Purgia.Core.SystemTools.DiskHistory.TakeNew(disks, DateTime.UtcNow));
            if (news.Count > 0)
                Notify(news[0].Finding.Level == Purgia.Core.SystemTools.DiskFindingLevel.Bad ? "A disk is failing" : "A disk needs attention",
                    $"{news[0].Disk.Name}: {news[0].Finding.Title}. {news[0].Finding.Text}", PendingAction.Disks, WinForms.ToolTipIcon.Warning);
            Log.Flush();
        }
        catch (Exception ex) { Log.Write("ERROR monitor disks: " + ex.Message); }
    }

    // ------------------------------------------------------------------ new Purgia version

    private async Task CheckAppUpdateAsync()
    {
        if (!App.Settings.CheckForAppUpdates || DateTime.UtcNow - _lastUpdateCheck < TimeSpan.FromHours(24)) return;
        _lastUpdateCheck = DateTime.UtcNow;
        // a lower version after a channel switch is offered only in the main window
        if (await UpdateService.CheckAsync() is { } version && !UpdateService.AvailableIsDowngrade)
            Notify("New Purgia version", $"Purgia {version} is ready. Click to update.", PendingAction.OpenApp);
    }

    // ------------------------------------------------------------------ browsers

    private int _browserTicks;

    private void CheckBrowsers()
    {
        if (++_browserTicks % 15 == 0) App.ReloadSettings(); // ~5 min
        if (!App.Settings.MonitorCleanBrowsersOnClose) return;
        foreach (var cat in BrowserCategories())
        {
            bool running = cat.ProcessNames.Any(RunningProcesses.Any);
            bool wasRunning = _browserRunning.TryGetValue(cat.Id, out var w) && w;
            _browserRunning[cat.Id] = running;
            if (wasRunning && !running) _ = CleanBrowserAsync(cat);
        }
    }

    private List<CleanCategory>? _browserCats;
    private List<CleanCategory> BrowserCategories() =>
        _browserCats ??= CategoryCatalog.Build().Where(c => c.Group == CleanGroup.Browsers).ToList();

    private async Task CleanBrowserAsync(CleanCategory cat)
    {
        await Task.Delay(TimeSpan.FromSeconds(5)); // the browser is still writing files while closing
        if (cat.ProcessNames.Any(RunningProcesses.Any)) return;
        App.ReloadSettings(); // exclusions may have been added since the last look
        try
        {
            var opt = new CleanOptions { Exclusions = App.Settings.Exclusions.ToList() };
            var r = await Task.Run(() => CleanEngine.Clean(CleanEngine.Scan(cat, opt), opt));
            App.AddStats(r.BytesFreed, r.FilesDeleted);
            if (r.BytesFreed > 50L * 1024 * 1024)
                Notify("Browser cache cleaned", $"{cat.Name.Replace(" – cache", "")}: freed {ByteSize.Format(r.BytesFreed)}", PendingAction.None);
        }
        catch (Exception ex) { Log.Write("ERROR monitor browser: " + ex.Message); }
    }

    public void Dispose()
    {
        _slowTimer.Stop();
        _browserTimer.Stop();
        _icon.Visible = false;
        _icon.Dispose();
        Log.Write("MONITOR stopped");
        Log.Flush();
    }
}
