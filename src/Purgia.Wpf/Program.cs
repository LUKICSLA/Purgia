using Purgia.Core.SystemTools;
using Velopack;

namespace Purgia.Wpf;

public static class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
        if (Services.SelfTest.IsRequested(args)) Services.SelfTest.Prepare(args); // before anything reads the settings

        // Velopack must run before WPF
        VelopackApp.Build()
            .OnBeforeUninstallFastCallback(_ => CleanupBeforeUninstall())
            .OnRestarted(_ => Services.ReleaseNotes.MarkRestartedAfterUpdate()) // started right after an update was applied
            .Run();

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
        app.Run();
    }

    /// <summary>Uninstall: remove integrations</summary>
    private static void CleanupBeforeUninstall()
    {
        try { ExplorerIntegration.Uninstall(); } catch { }
        try { UninstallMenu.Uninstall(); } catch { }
        try { EraseMenu.Uninstall(); } catch { }
        try { TrayAutostart.Set(false, ""); } catch { }
        try { AutoClean.Remove(); } catch { }
        try
        {
            // stop the monitor so Velopack can finish
            if (EventWaitHandle.TryOpenExisting(Services.TrayMonitor.ExitEventName, out var ev)) { ev.Set(); ev.Dispose(); }
        }
        catch { }
    }
}
