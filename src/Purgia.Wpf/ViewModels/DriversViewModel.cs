using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Input;
using Purgia.Core.SystemTools;
using Purgia.Core.Util;
using Purgia.Wpf.Mvvm;
using Purgia.Wpf.Services;

namespace Purgia.Wpf.ViewModels;

public sealed class DriverUpdateRowVm(DriverUpdate update, Action onChanged) : ObservableObject
{
    private bool _isChecked = true;
    private string _status = "";

    public DriverUpdate Update { get; } = update;
    public string Title => Update.Title;
    public string Class => Update.Class;
    public string Manufacturer => Update.Manufacturer;
    public DateTime? Date => Update.Date;
    public long Size => Update.Size;
    public bool IsChecked { get => _isChecked; set { if (SetProperty(ref _isChecked, value)) onChanged(); } }
    public string Status { get => _status; set => SetProperty(ref _status, value); }
}

public sealed class InstalledDriverRowVm(InstalledDriver d)
{
    public InstalledDriver Driver { get; } = d;
    public string Device => Driver.Device;
    public string Class => Driver.Class;
    public string Manufacturer => Driver.Manufacturer;
    public string Version => Driver.Version;
    public DateTime? Date => Driver.Date;
    public string AgeText => Driver.AgeYears is { } y ? (y < 1 ? "< 1 year" : $"{y:0} years") : "";
    public bool IsOld => Driver.AgeYears > 5 && Driver.Manufacturer is not ("Microsoft" or "(Standard system devices)" or "(Standard disk drives)");
    public string Note => !Driver.Signed ? "Not signed" : IsOld ? "Old – check the manufacturer's website" : "";
}

/// <summary>Driver updates from Windows Update and an overview of installed drivers</summary>
public sealed class DriversViewModel : PageViewModel
{
    private string _summary = "Click Check – Windows Update is asked for newer drivers for your hardware.";
    private bool _restorePoint = true;
    private volatile string _live = "";

    public DriversViewModel()
    {
        CheckCommand = new AsyncCommand(CheckAsync, () => IsIdle);
        InstallCommand = new AsyncCommand(InstallAsync, () => IsIdle && Updates.Any(u => u.IsChecked));
        DeviceManagerCommand = new RelayCommand(() => Launch("devmgmt.msc"));
        OptionalUpdatesCommand = new RelayCommand(() => Launch("ms-settings:windowsupdate-optionalupdates"));
    }

    public override string Title => "Drivers";
    public override string Glyph => ""; // chip

    public ObservableCollection<DriverUpdateRowVm> Updates { get; } = new();
    public ObservableCollection<InstalledDriverRowVm> Installed { get; } = new();
    public string Summary { get => _summary; private set => SetProperty(ref _summary, value); }
    public bool RestorePoint { get => _restorePoint; set => SetProperty(ref _restorePoint, value); }
    public ICommand CheckCommand { get; }
    public ICommand InstallCommand { get; }
    public ICommand DeviceManagerCommand { get; }
    public ICommand OptionalUpdatesCommand { get; }

    private static void Launch(string target)
    {
        try { Process.Start(new ProcessStartInfo(target) { UseShellExecute = true })?.Dispose(); }
        catch (Exception ex) { Dialogs.Error(ex.Message); }
    }

    private async Task CheckAsync()
    {
        Updates.Clear();
        Installed.Clear();
        await RunBusyAsync("Asking Windows Update for drivers…", async ct =>
        {
            var updatesTask = DriverUpdates.CheckAsync(ct);
            var installedTask = DriverUpdates.ListInstalledAsync(ct);
            List<DriverUpdate> updates;
            try { updates = await updatesTask; }
            catch (InvalidOperationException ex) { updates = new(); Summary = ex.Message; }
            foreach (var u in updates.OrderBy(u => u.Class)) Updates.Add(new DriverUpdateRowVm(u, CommandManager.InvalidateRequerySuggested));
            var installed = await installedTask;
            foreach (var d in installed) Installed.Add(new InstalledDriverRowVm(d));
            int old = Installed.Count(i => i.IsOld), unsigned = installed.Count(d => !d.Signed);
            if (updates.Count > 0 || Summary.StartsWith("Click"))
                Summary = (updates.Count == 0 ? "All drivers are up to date according to Windows Update." : $"Windows Update offers {updates.Count} newer {(updates.Count == 1 ? "driver" : "drivers")}.") +
                          $" Installed drivers: {installed.Count:N0}" + (old > 0 ? $", {old} older than 5 years" : "") + (unsigned > 0 ? $", {unsigned} not signed" : "") + ".";
            StatusText = "Check finished.";
        });
    }

    private async Task InstallAsync()
    {
        if (!Admin.IsElevated)
        {
            if (Dialogs.Confirm("Installing drivers needs administrator rights.\n\nRestart Purgia as administrator?"))
                if (Admin.RestartElevated()) Application.Current.Shutdown();
            return;
        }
        var rows = Updates.Where(u => u.IsChecked).ToList();
        if (!Dialogs.Confirm($"Install {rows.Count} driver {(rows.Count == 1 ? "update" : "updates")} from Windows Update?\n\n" +
                             "The drivers are signed by Microsoft and offered for exactly this hardware. " +
                             (RestorePoint ? "A restore point is created first, so the previous state can be brought back. " : "") +
                             "The screen may flicker while a graphics driver is replaced; a restart may be needed.", "Install drivers"))
            return;
        bool reboot = false;
        string? rp = null;
        await RunBusyAsync("Installing drivers…", async ct =>
        {
            foreach (var r in rows) r.Status = "Waiting…";
            var (results, needsReboot, restore) = await DriverUpdates.InstallAsync(rows.Select(r => r.Update.Id).ToList(), RestorePoint, l => _live = l, ct);
            reboot = needsReboot;
            rp = restore;
            foreach (var r in rows)
            {
                var res = results.FirstOrDefault(x => x.Id == r.Update.Id);
                r.Status = res is null ? "Not offered any more" : res.Succeeded ? "✓ Installed" : $"Failed (code {res.ResultCode})";
                if (res?.Succeeded == true) r.IsChecked = false;
            }
            int ok = results.Count(x => x.Succeeded);
            StatusText = $"Installed {ok} of {rows.Count} drivers.";
            LiveLog.Done(StatusText);
        }, () => _live);
        var msg = StatusText + (rp is null ? "" : "\n" + rp);
        if (reboot)
        {
            if (Dialogs.Confirm(msg + "\n\nWindows needs a restart to finish installing the drivers. Restart now?", "Restart needed"))
                Process.Start(new ProcessStartInfo("shutdown.exe", "/r /t 5") { UseShellExecute = false, CreateNoWindow = true })?.Dispose();
        }
        else Dialogs.Info(msg);
    }
}
