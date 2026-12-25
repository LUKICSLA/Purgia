using System.Reflection;
using System.Windows;
using System.Windows.Threading;
using Purgia.Core.Cleaning;
using Purgia.Core.IO;
using Purgia.Core.SystemTools;
using Purgia.Core.Util;
using Purgia.Wpf.Services;

namespace Purgia.Wpf;

public partial class App : Application
{
    public static AppSettings Settings { get; private set; } = new();

    /// <summary>This process runs in monitoring mode (--tray)</summary>
    public static bool IsTrayProcess => _tray is not null;

    private static TrayMonitor? _tray;
    private static Mutex? _trayMutex;
    private static EventWaitHandle? _trayExit;

    /// <summary>The settings as this process last read or wrote them; what differs from it was changed here</summary>
    private static AppSettings _stored = new();

    /// <summary>Takes over what another window, the monitor or automatic cleanup has saved, e.g. a new exclusion before something is deleted</summary>
    public static void ReloadSettings()
    {
        if (SettingsStore.TryLoad() is { } now)
        {
            Settings = SettingsStore.Merge(_stored, Settings, now);
            _stored = now;
        }
        ApplyRuntimeSettings();
    }

    /// <summary>Display version, incl. a pre-release suffix (e.g. 1.0.8-nightly.20261208.15)</summary>
    public static string Version { get; } = ReadVersion();

    private static string ReadVersion()
    {
        var asm = Assembly.GetExecutingAssembly();
        var info = asm.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (!string.IsNullOrWhiteSpace(info)) return info.Split('+')[0]; // without the "+commit" suffix
        return asm.GetName().Version is { } v ? $"{v.Major}.{v.Minor}.{v.Build}" : "1.0.0";
    }

    /// <summary>Adds to the freed-space statistics</summary>
    public static void AddStats(long bytes, long files)
    {
        Settings.AddStats(bytes, files);
        CountActivity(bytes, files);
        SaveSettings();
    }

    /// <summary>The same numbers day by day (Activity page)</summary>
    private static void CountActivity(long bytes, long files)
    {
        ActivityStore.Count(ActivityCounter.BytesFreed, bytes);
        ActivityStore.Count(ActivityCounter.FilesDeleted, files);
        if (bytes > 0 || files > 0) ActivityStore.Count(ActivityCounter.Cleanups);
    }

    /// <summary>Every window, the monitor and automatic cleanup are separate processes with their own copy of the settings,
    /// so only what was changed here is written and nobody overwrites what another one changed or counted</summary>
    public static void SaveSettings()
    {
        var merged = SettingsStore.SaveChanges(_stored, Settings, out bool saved);
        if (saved)
        {
            Settings = merged;
            _stored = SettingsStore.Clone(Settings);
        }
        else ReportNotSaved(); // the changes stay here and are written with the next save
        ApplyRuntimeSettings();
    }

    private static bool _notSavedShown;

    /// <summary>Once is enough; the monitor and automatic cleanup have no window and only log it</summary>
    private static void ReportNotSaved()
    {
        if (_notSavedShown || IsTrayProcess) return;
        Current?.Dispatcher.BeginInvoke(() =>
        {
            if (_notSavedShown || Current.MainWindow is not { IsVisible: true }) return;
            _notSavedShown = true;
            Dialogs.Error($"Your settings could not be saved, so the last change (for example an exclusion) is lost when you close Purgia.\n\n{SettingsStore.FilePath}\n\n" +
                          "Check that the drive is not full and that no other program blocks the file.");
        });
    }

    /// <summary>What an erase of the free space or a move of a folder left behind when Purgia was ended or the power went out</summary>
    private static async Task FinishInterruptedAsync()
    {
        var (freed, moves) = await Task.Run(() =>
        {
            long bytes = 0;
            foreach (var d in System.IO.DriveInfo.GetDrives())
                try { if (d.DriveType is System.IO.DriveType.Fixed or System.IO.DriveType.Removable && d.IsReady) bytes += Wiper.RemoveUnfinished(d.Name); }
                catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException) { }
            List<MoveJournal.Recovery> found = new();
            try { found = MoveJournal.Recover(); } catch (Exception ex) { Log.Write("ERROR interrupted moves: " + ex.Message); }
            return (bytes, found);
        });
        if (freed > 0) LiveLog.Done($"Removed the rest of an interrupted free space erase, {ByteSize.Format(freed)} is free again");
        if (moves.Count == 0) return;
        ReloadSettings();
        foreach (var m in moves)
        {
            if (m.Returned is { } back) Settings.MovedFolders.RemoveAll(x => x.Original == back.Original && x.Target == back.Target);
            if (m.Moved is { } moved && !Settings.MovedFolders.Any(x => x.Original == moved.Original)) Settings.MovedFolders.Add(moved);
        }
        SaveSettings();
        Dialogs.Info("Moving a folder to another drive was interrupted last time.\n\n" + string.Join("\n\n", moves.Select(m => m.Message)));
    }

    /// <summary>Applies core settings</summary>
    private static void ApplyRuntimeSettings()
    {
        Log.Enabled = Settings.WriteLog;
        Purgia.Core.Analysis.AdvisorStore.Learn = Settings.AdvisorLearn;
        Deleter.SecureMethod = Settings.SecureDeleteAll ? WipeMethods.Get(Settings.SecureDeleteWipe) : null;
        MftIndex.Enabled = Settings.FastDriveScan;
        ScanTuning.MaxThreads = Settings.ScanThreads;
        ScanTuning.SetSkippedDirectories(Settings.SkipVirtualizedFolders
            ? ScanTuning.DefaultVirtualizedDirectories()
            : Enumerable.Empty<string>());
    }

    /// <summary>Custom rules or exclusions changed in Settings, older analyses are no longer true</summary>
    public static event Action? CustomRulesChanged;
    public static void RaiseCustomRulesChanged() => CustomRulesChanged?.Invoke();

    /// <summary>Saves the Settings dialog</summary>
    /// <param name="opened">What the dialog was filled with</param>
    public static void ReplaceSettings(AppSettings opened, AppSettings edited)
    {
        ReloadSettings();
        Settings = SettingsStore.Merge(opened, edited, Settings);
        SaveSettings();
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        Settings = SettingsStore.Load();
        _stored = SettingsStore.Clone(Settings);
        ApplyRuntimeSettings();
        ActivityStore.Enabled = true;
        CleanEngine.Cleaned += Purgia.Core.Analysis.AdvisorStore.OnCleaned; // window, monitor and automatic cleanup
        Log.Prune(Math.Max(1, Settings.KeepLogsDays));

        DispatcherUnhandledException += OnUnhandled;
        base.OnStartup(e);
        ThemeManager.Apply(ThemeManager.Parse(Settings.Theme));

        var args = e.Args;
        if (SelfTest.IsRequested(args))
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            SelfTest.Run(this);
            return;
        }

        if (args.Any(a => a.Equals("--auto-clean", StringComparison.OrdinalIgnoreCase)))
        {
            RunAutoClean();
            Shutdown();
            return;
        }

        if (args.Any(a => a.Equals("--defrag", StringComparison.OrdinalIgnoreCase)))
        {
            RunScheduledDefrag();
            Shutdown();
            return;
        }

        if (args.Any(a => a.Equals("--tray", StringComparison.OrdinalIgnoreCase)))
        {
            StartTray();
            return;
        }

        // several items erased from Explorer start Purgia once per item - the first window takes them all
        int er = Array.FindIndex(args, a => a.Equals("--erase", StringComparison.OrdinalIgnoreCase));
        string? eraseArg = er >= 0 && er + 1 < args.Length ? args[er + 1].Trim('"') : null;
        bool forwarded = false;
        try { forwarded = eraseArg is not null && EraseQueue.TryForward(eraseArg); }
        catch (Exception ex) { Log.Write("ERASE QUEUE: " + ex.Message); }
        if (forwarded)
        {
            Shutdown();
            return;
        }

        RecordFreeSpace();
        var window = new MainWindow();
        MainWindow = window;
        // started for one task from Explorer - don't scan next to it and don't cover it with the tour
        bool forTask = args.Any(a => a.StartsWith("--", StringComparison.Ordinal));
        ShowNewsWhenReady(window, withTour: !forTask);
        window.Show();
        if (window.DataContext is ViewModels.MainViewModel mainVm)
        {
            _ = mainVm.CheckAppUpdateAsync();
            if (!forTask) _ = mainVm.Dashboard.AdviseOnStartAsync();
        }
        RefreshIntegrations();
        _ = FinishInterruptedAsync();

        EraseQueue.StartServer(path => Current.Dispatcher.BeginInvoke(() =>
        {
            (window.DataContext as ViewModels.MainViewModel)?.EraseFromCommandLine(path);
            if (window.WindowState == WindowState.Minimized) window.WindowState = WindowState.Normal;
            window.Activate();
        }));
        if (eraseArg is not null)
            window.Loaded += (_, _) => (window.DataContext as ViewModels.MainViewModel)?.EraseFromCommandLine(eraseArg);

        int u = Array.FindIndex(args, a => a.Equals("--uninstall", StringComparison.OrdinalIgnoreCase));
        if (u >= 0 && u + 1 < args.Length && File.Exists(args[u + 1].Trim('"')))
        {
            var file = args[u + 1].Trim('"');
            window.Loaded += (_, _) => (window.DataContext as ViewModels.MainViewModel)?.UninstallFromCommandLine(file);
        }

        int i = Array.FindIndex(args, a => a.Equals("--analyze", StringComparison.OrdinalIgnoreCase));
        if (i >= 0 && i + 1 < args.Length && Directory.Exists(args[i + 1].Trim('"')))
        {
            var path = args[i + 1].Trim('"');
            window.Loaded += (_, _) => (window.DataContext as ViewModels.MainViewModel)?.AnalyzeFromCommandLine(path);
        }
    }

    /// <summary>Theme keys for the "What's new" window</summary>
    private static readonly WhatsNewTheme WhatsNewLook = new(
        Background: "WindowBgBrush", Surface: "CardBrush", Border: "BorderBrush",
        Text: "TextBrush", Muted: "MutedBrush", Link: "AccentTextBrush",
        PrimaryButtonStyle: "AccentButton");

    /// <summary>First start of the main window after an update: the automatically generated release notes of the new version (shown once).
    /// Then the guided tour, once for every user, new or existing. One after the other: the release notes are a modal window.</summary>
    private static void ShowNewsWhenReady(MainWindow window, bool withTour) =>
        window.ContentRendered += (_, _) => window.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() =>
        {
            if (ReleaseNotes.TakeForStartup() is { } info)
            {
                Log.Write($"UPDATE showing release notes {info.PreviousVersion ?? "?"} -> {info.Version}");
                WhatsNewWindow.ShowFor(window, "Purgia", info, WhatsNewLook, UpdateService.RepoUrl);
            }
            if (withTour && window.IsVisible) OfferWeeklyDefrag();
            if (withTour && window.IsVisible && Tour.TourSeen.TakeFirst()) window.StartTour();
        }));

    /// <summary>A newer .msi removed the weekly defragmentation with the old version; only an administrator can create it again</summary>
    private static async void OfferWeeklyDefrag()
    {
        try
        {
            if (!UpdateService.IsInstalled || !RemovedTasks.HasDefrag) return;
            bool wanted = !Purgia.Core.Defrag.ScheduledDefrag.Exists() && Dialogs.Confirm(
                "Installing Purgia again turned off the weekly defragmentation of your hard drives.\n\nTurn it back on? Windows asks for permission.", "Weekly defragmentation");
            RemovedTasks.ForgetDefrag(); // asked once, the switch is on the Defragmentation page
            if (!wanted) return;
            if (await Admin.RunElevatedAsync(Purgia.Core.Defrag.ScheduledDefrag.RestoreArgument) != 0)
                Dialogs.Error("The weekly defragmentation is still off. You can turn it on on the Defragmentation page.");
        }
        catch (Exception ex) { Log.Write("ERROR weekly defragmentation not restored: " + ex.Message); }
    }

    /// <summary>"What's new" (sidebar version, Settings › Purgia updates): the release notes of the running version, any time</summary>
    public static void ShowReleaseNotes()
    {
        var owner = Current.Windows.OfType<Window>().FirstOrDefault(w => w.IsActive) ?? Current.MainWindow;
        if (ReleaseNotes.ForCurrentVersion() is { } info)
        {
            WhatsNewWindow.ShowFor(owner, "Purgia", info, WhatsNewLook, UpdateService.RepoUrl);
            return;
        }
        if (Dialogs.Confirm($"Purgia {Version}\n\nRelease notes are part of the installed version (Setup) – this copy has none.\n\n" +
                            "Open the releases page on GitHub?", "What's new"))
            WhatsNewWindow.OpenUrl(UpdateService.RepoUrl + "/releases");
    }

    /// <summary>Re-registers integrations (new exe path, legacy names)</summary>
    private static void RefreshIntegrations()
    {
        var exe = Environment.ProcessPath;
        if (string.IsNullOrEmpty(exe)) return;
        var s = Settings;
        bool replaced = UpdateService.IsInstalled && (ReleaseNotes.VersionChanged || RemovedTasks.HasCleanup);
        Task.Run(() =>
        {
            try { if (s.ExplorerContextMenu) ExplorerIntegration.Install(exe); } catch (Exception ex) { Log.Write("INTEGRATION refresh: " + ex.Message); }
            try { if (s.ExplorerUninstallMenu) UninstallMenu.Install(exe); } catch (Exception ex) { Log.Write("INTEGRATION refresh: " + ex.Message); }
            try { if (s.ExplorerEraseMenu) EraseMenu.Install(exe); } catch (Exception ex) { Log.Write("INTEGRATION refresh: " + ex.Message); }
            try { if (s.MonitorEnabled) TrayAutostart.Set(true, exe); } catch (Exception ex) { Log.Write("MONITOR refresh: " + ex.Message); }
            try
            {
                AutoClean.MigrateLegacy(AutoCleanRules.From(s), exe);
            }
            catch (Exception ex) { Log.Write("AUTOCLEAN refresh: " + ex.Message); }
            try
            {
                // only with the real data: the self-test and run-clean.ps1 must not touch the installed copy
                if (Environment.GetEnvironmentVariable(AppFolders.Variable) is null && Installation.TakeOver(exe, AutoCleanRules.From(s), StopMonitor) && s.MonitorEnabled)
                    Current.Dispatcher.BeginInvoke(() => ApplyMonitor(true));
            }
            catch (Exception ex) { Log.Write("ERROR taking over from the old copy: " + ex.Message); }
            if (!replaced) return;
            // an update ends the monitor, and a newer .msi removes the task of the old version
            if (s.MonitorEnabled) Current.Dispatcher.BeginInvoke(() =>
            {
                try { ApplyMonitor(true); } catch (Exception ex) { Log.Write("ERROR monitor not started again: " + ex.Message); }
            });
            try
            {
                AutoClean.RestoreMissing(AutoCleanRules.From(s), exe);
                RemovedTasks.ForgetCleanup();
            }
            catch (Exception ex) { Log.Write("ERROR automatic cleanup not restored: " + ex.Message); }
        });
    }

    private void StartTray()
    {
        _trayMutex = new Mutex(true, TrayMonitor.MutexName, out bool created);
        if (!created) { Shutdown(); return; } // the monitor is already running
        ShutdownMode = ShutdownMode.OnExplicitShutdown;
        _tray = new TrayMonitor(OpenUi);

        // another Purgia process (disabling in Settings) can stop the monitor
        var exitEvent = _trayExit = new EventWaitHandle(false, EventResetMode.AutoReset, TrayMonitor.ExitEventName);
        new Thread(() =>
        {
            using (exitEvent) exitEvent.WaitOne();
            Dispatcher.Invoke(() =>
            {
                if (!IsTrayProcess) return; // only the icon was removed, the window stays
                if (IsWorking) StopThisMonitor();
                else Shutdown();
            });
        }) { IsBackground = true, Name = "Purgia.TrayExit" }.Start();
    }

    /// <summary>Shows the main window and optionally runs an action</summary>
    public static void OpenUi(Action<ViewModels.MainViewModel>? then)
    {
        if (Current.MainWindow is MainWindow { IsVisible: true } existing)
        {
            if (existing.WindowState == WindowState.Minimized) existing.WindowState = WindowState.Normal;
            existing.Activate();
            if (existing.DataContext is ViewModels.MainViewModel vm) then?.Invoke(vm);
            return;
        }
        var w = new MainWindow();
        Current.MainWindow = w;
        ShowNewsWhenReady(w, withTour: then is null);
        w.Loaded += (_, _) =>
        {
            if (w.DataContext is not ViewModels.MainViewModel vm) return;
            then?.Invoke(vm);
            _ = vm.CheckAppUpdateAsync();
            if (then is null) _ = vm.Dashboard.AdviseOnStartAsync();
        };
        w.Show();
        w.Activate();
    }

    /// <summary>Turns monitoring on/off</summary>
    public static void ApplyMonitor(bool enabled)
    {
        var exe = Environment.ProcessPath ?? "";
        TrayAutostart.Set(enabled, exe);
        if (enabled)
        {
            if (!Mutex.TryOpenExisting(TrayMonitor.MutexName, out var m))
                DesktopUser.Start(exe, "--tray"); // with normal rights, as at sign-in
            else m.Dispose();
        }
        else if (IsTrayProcess)
        {
            StopThisMonitor();
        }
        else StopMonitor();
    }

    /// <summary>Monitor in this process: removes the icon. An open window stays, with whatever is in progress in it</summary>
    public static void StopThisMonitor()
    {
        if (!IsTrayProcess) return;
        if (Current.MainWindow is not MainWindow { IsVisible: true }) { Current.Shutdown(); return; }
        _tray?.Dispose();
        _tray = null;
        // the monitor can be turned on again while the window is open: in a new process, which this one must not hold back
        try { _trayMutex?.ReleaseMutex(); } catch (ApplicationException) { }
        _trayMutex?.Dispose();
        _trayMutex = null;
        try { _trayExit?.Set(); } catch (ObjectDisposedException) { } // ends the waiting thread
        _trayExit = null;
        Current.ShutdownMode = ShutdownMode.OnMainWindowClose;
    }

    /// <summary>An operation is in progress in the window</summary>
    public static bool IsWorking => Current.Windows.OfType<MainWindow>().Any(w => w.IsWorking);

    /// <summary>Ends Purgia without a question; ask before, Windows ignores a "no" once the shutdown has started</summary>
    public static async Task QuitAsync()
    {
        await StopWorkAsync();
        Current.Shutdown();
    }

    /// <summary>Cancels what is in progress before Purgia ends another way than with <see cref="QuitAsync"/></summary>
    public static Task StopWorkAsync() => Task.WhenAll(Current.Windows.OfType<MainWindow>().Select(w => w.StopWorkAsync()).ToList());

    /// <summary>Purgia does not end after all</summary>
    public static void ResumeWork()
    {
        foreach (var w in Current.Windows.OfType<MainWindow>()) w.ResumeWork();
    }

    /// <summary>Windows is about to restart or sign out. It then shows that Purgia is working and lets the user decide (see <see cref="WorkGuard"/>)</summary>
    protected override void OnSessionEnding(SessionEndingCancelEventArgs e)
    {
        if (IsWorking) e.Cancel = true;
        base.OnSessionEnding(e);
    }

    /// <summary>Asks the monitor in another process to exit</summary>
    private static void StopMonitor()
    {
        if (!EventWaitHandle.TryOpenExisting(TrayMonitor.ExitEventName, out var ev)) return;
        ev.Set();
        ev.Dispose();
    }

    /// <summary>Auto-clean mode (no window)</summary>
    private static void RunAutoClean()
    {
        try
        {
            var r = Task.Run(() => AutoClean.RunNow(Settings, AutoCleanTrigger.Schedule, CancellationToken.None)).GetAwaiter().GetResult();
            ReloadSettings(); // the cleanup took a while
            Settings.AddStats(r.Freed, r.Files);
            CountActivity(r.Freed, r.Files);
            Settings.LastAutoCleanText = null; // the history has it
            if (Settings.AutoCleanNotify && r.NotNeeded.Length == 0) TrayMonitor.ShowOnce("Automatic cleanup", $"Purgia {r.Summary}.");
        }
        catch (Exception ex)
        {
            Log.Write("ERROR automatic cleanup: " + ex);
            Settings.LastAutoCleanText = $"{DateTime.Now:d MMM yyyy HH:mm} – error: {ex.Message}";
        }
        SaveSettings();
        Log.Flush();
    }

    /// <summary>Last automatic cleanup in one line, empty = none yet (the setting is from versions without the history)</summary>
    public static string LastAutoClean() => AutoCleanHistory.Load().FirstOrDefault()?.Text ?? Settings.LastAutoCleanText ?? "";

    /// <summary>Daily free space sample for the disk-full forecast</summary>
    internal static void RecordFreeSpace()
    {
        try
        {
            ReloadSettings();
            Purgia.Core.Analysis.DiskForecast.RecordAll(Settings.FreeSpaceHistory, DateTime.UtcNow);
            SaveSettings();
        }
        catch (Exception ex) { Log.Write("free space sample failed: " + ex.Message); }
    }

    private static void RunScheduledDefrag()
    {
        try { Purgia.Core.Defrag.ScheduledDefrag.Renew(); } // started by the task of an older version
        catch (Exception ex) { Log.Write("ERROR scheduled defrag not renewed: " + ex.Message); }
        try
        {
            var text = Task.Run(() => Purgia.Core.Defrag.ScheduledDefrag.RunNow(CancellationToken.None)).GetAwaiter().GetResult();
            Settings.LastDefragText = $"{DateTime.Now:d MMM yyyy HH:mm} - {text}";
        }
        catch (Exception ex)
        {
            Log.Write("ERROR scheduled defrag: " + ex);
            Settings.LastDefragText = $"{DateTime.Now:d MMM yyyy HH:mm} - error: {ex.Message}";
        }
        SaveSettings();
        Log.Flush();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _tray?.Dispose();
        try { _trayMutex?.ReleaseMutex(); } catch { }
        _trayMutex?.Dispose();
        // no saving here: every change is saved right away, and this copy may be older than what the monitor has written
        Log.Flush();
        base.OnExit(e);
    }

    private static void OnUnhandled(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        Log.Write("CRASH " + e.Exception);
        Log.Flush();
        if (Dialogs.Intercept is not null) { SelfTest.Unhandled(e.Exception); e.Handled = true; return; }
        Dialogs.Error("An unexpected error occurred:\n\n" + e.Exception.Message);
        e.Handled = true;
    }
}
