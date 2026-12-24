using Purgia.Core.SystemTools;
using Purgia.Core.Util;
using Velopack;

namespace Purgia.Wpf;

public static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        // the weekly task runs as SYSTEM; the updater of Program Files starts Purgia as administrator
        if (args.Contains("--defrag") && Purgia.Core.Defrag.ScheduledDefrag.RunFromTask()) return 0;
        if (Services.AllUsersInstall.HandleRestart(args)) return 0;

        if (Services.SelfTest.IsRequested(args)) Services.SelfTest.Prepare(args); // before anything reads the settings

        AppFolders.MoveOldData(); // before the first line of the log, and also before an uninstall by Setup.exe deletes the old folder

        // Velopack must run before WPF
        bool installing = Services.AllUsersInstall.IsRequested(args);
        VelopackApp.Build()
            // in Program Files only a process that downloaded the update itself as administrator may install it, never one waiting in the user's folder
            .SetAutoApplyOnStartup(!installing && Installation.Kind != InstallKind.AllUsers)
            .OnBeforeUninstallFastCallback(_ => CleanupBeforeUninstall())
            .OnRestarted(_ => Services.ReleaseNotes.MarkRestartedAfterUpdate()) // started right after an update was applied
            .Run();

        if (installing) return Services.AllUsersInstall.Run(args);
        if (args.Contains(Purgia.Core.Defrag.ScheduledDefrag.RestoreArgument)) return Purgia.Core.Defrag.ScheduledDefrag.Restore();

        // the disks answer while WPF starts; the window then uses the same answer (a sleeping hard disk needs seconds)
        Task.Run(() => Purgia.Core.Util.LocalDrives.Get());

        // English UI -> English number/date formatting
        var culture = System.Globalization.CultureInfo.GetCultureInfo("en-GB");
        System.Globalization.CultureInfo.DefaultThreadCurrentCulture = culture;
        System.Globalization.CultureInfo.DefaultThreadCurrentUICulture = culture;
        Thread.CurrentThread.CurrentCulture = culture;
        Thread.CurrentThread.CurrentUICulture = culture;
        System.Windows.FrameworkElement.LanguageProperty.OverrideMetadata(typeof(System.Windows.FrameworkElement),
            new System.Windows.FrameworkPropertyMetadata(System.Windows.Markup.XmlLanguage.GetLanguage(culture.IetfLanguageTag)));

        var app = new App();
        app.InitializeComponent();
        return app.Run();
    }

    /// <summary>Uninstall: remove integrations. Runs also when a newer .msi replaces this version</summary>
    private static void CleanupBeforeUninstall()
    {
        try
        {
            RemovedTasks.Remember(cleanup: AutoClean.TaskState(Environment.ProcessPath ?? "") is AutoCleanTaskState.Ok or AutoCleanTaskState.OtherProgram,
                defrag: Purgia.Core.Defrag.ScheduledDefrag.Exists());
        }
        catch { }
        try { ExplorerIntegration.Uninstall(); } catch { }
        try { UninstallMenu.Uninstall(); } catch { }
        try { EraseMenu.Uninstall(); } catch { }
        try { TrayAutostart.Set(false, ""); } catch { }
        try { AutoClean.Remove(); } catch { }
        try { Purgia.Core.Defrag.ScheduledDefrag.RemoveOnUninstall(); } catch { }
        try
        {
            // stop the monitor so Velopack can finish
            if (EventWaitHandle.TryOpenExisting(Services.TrayMonitor.ExitEventName, out var ev)) { ev.Set(); ev.Dispose(); }
        }
        catch { }
    }
}
