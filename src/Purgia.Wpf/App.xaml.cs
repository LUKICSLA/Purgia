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

    /// <summary>Reloads settings from disk</summary>
    public static void ReloadSettings()
    {
        Settings = SettingsStore.Load();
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

    /// <summary>Adds to the freed-space statistics. The window, the monitor and automatic cleanup are separate processes with their own copy
    /// of the settings, so the current counters are read first and nobody overwrites what another one counted or changed.</summary>
    public static void AddStats(long bytes, long files)
    {
        SyncWithStored();
        Settings.AddStats(bytes, files);
        CountActivity(bytes, files);
        SettingsStore.Save(Settings);
    }

    /// <summary>The same numbers day by day (Activity page)</summary>
    private static void CountActivity(long bytes, long files)
    {
        ActivityStore.Count(ActivityCounter.BytesFreed, bytes);
        ActivityStore.Count(ActivityCounter.FilesDeleted, files);
        if (bytes > 0 || files > 0) ActivityStore.Count(ActivityCounter.Cleanups);
    }

    /// <summary>Without a window everything on disk is newer than our copy; the window owns the settings and takes over only the counters</summary>
    private static void SyncWithStored()
    {
        var stored = SettingsStore.Load();
        if (Current?.MainWindow is MainWindow) { Settings.TakeCounters(stored); return; }
        Settings = stored;
        ApplyRuntimeSettings();
    }

    public static void SaveSettings()
    {
        if (Current?.MainWindow is MainWindow) Settings.TakeCounters(SettingsStore.Load());
        ApplyRuntimeSettings();
        SettingsStore.Save(Settings);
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

    /// <summary>Custom rules changed in Settings</summary>
    public static event Action? CustomRulesChanged;
    public static void RaiseCustomRulesChanged() => CustomRulesChanged?.Invoke();

    public static void ReplaceSettings(AppSettings s)
    {
        Settings = s;
        SaveSettings();
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        Settings = SettingsStore.Load();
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
            if (withTour && window.IsVisible && Tour.TourSeen.TakeFirst()) window.StartTour();
        }));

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
        });
    }

    private void StartTray()
    {
        _trayMutex = new Mutex(true, TrayMonitor.MutexName, out bool created);
        if (!created) { Shutdown(); return; } // the monitor is already running
        ShutdownMode = ShutdownMode.OnExplicitShutdown;
        _tray = new TrayMonitor(OpenUi);

        // another Purgia process (disabling in Settings) can stop the monitor
        var exitEvent = new EventWaitHandle(false, EventResetMode.AutoReset, TrayMonitor.ExitEventName);
        new Thread(() => { exitEvent.WaitOne(); Dispatcher.Invoke(() => Shutdown()); }) { IsBackground = true, Name = "Purgia.TrayExit" }.Start();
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
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(exe, "--tray") { UseShellExecute = false })?.Dispose();
            else m.Dispose();
        }
        else if (IsTrayProcess)
        {
            // monitor in this process - drop the icon, keep the window
            _tray?.Dispose();
            _tray = null;
            Current.ShutdownMode = ShutdownMode.OnMainWindowClose;
        }
        else if (EventWaitHandle.TryOpenExisting(TrayMonitor.ExitEventName, out var ev))
        {
            ev.Set();
            ev.Dispose();
        }
    }

    /// <summary>Auto-clean mode (no window)</summary>
    private static void RunAutoClean()
    {
        try
        {
            var r = Task.Run(() => AutoClean.RunNow(Settings, AutoCleanTrigger.Schedule, CancellationToken.None)).GetAwaiter().GetResult();
            SyncWithStored(); // the cleanup took a while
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
        SettingsStore.Save(Settings);
        Log.Flush();
    }

    /// <summary>Last automatic cleanup in one line, empty = none yet (the setting is from versions without the history)</summary>
    public static string LastAutoClean() => AutoCleanHistory.Load().FirstOrDefault()?.Text ?? Settings.LastAutoCleanText ?? "";

    /// <summary>Daily free space sample for the disk-full forecast</summary>
    internal static void RecordFreeSpace()
    {
        try
        {
            SyncWithStored();
            Purgia.Core.Analysis.DiskForecast.RecordAll(Settings.FreeSpaceHistory, DateTime.UtcNow);
            SettingsStore.Save(Settings);
        }
        catch (Exception ex) { Log.Write("free space sample failed: " + ex.Message); }
    }

    private static void RunScheduledDefrag()
    {
        try
        {
            var text = Task.Run(() => Purgia.Core.Defrag.ScheduledDefrag.RunNow(CancellationToken.None)).GetAwaiter().GetResult();
            SyncWithStored(); // it may have run for hours
            Settings.LastDefragText = $"{DateTime.Now:d MMM yyyy HH:mm} - {text}";
        }
        catch (Exception ex)
        {
            Log.Write("ERROR scheduled defrag: " + ex);
            Settings.LastDefragText = $"{DateTime.Now:d MMM yyyy HH:mm} - error: {ex.Message}";
        }
        SettingsStore.Save(Settings);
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
