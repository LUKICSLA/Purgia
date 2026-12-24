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
    public string Note => !Driver.Signed ? "Not signed" : IsOld ? "Old - check the manufacturer's website" : "";
}

public sealed class VendorRowVm(VendorOffer offer) : ObservableObject
{
    private string _status = "";

    public VendorOffer Offer { get; } = offer;
    public string Device => Offer.Gpu.Name;
    public string Vendor => Offer.Gpu.Vendor;
    public string Installed => Offer.Installed;
    public string Latest => Offer.Latest ?? "-";
    public DateTime? Released => Offer.Released;
    public string Note => Offer.UpdateAvailable ? "Newer driver available: " + Offer.Note : Offer.Note;
    public bool UpdateAvailable => Offer.UpdateAvailable;
    public string Status { get => _status; set => SetProperty(ref _status, value); }
}

public sealed class StoreRowVm(StoreCandidate c, Action onChanged) : ObservableObject
{
    private bool _isChecked = c.Recommended;
    private string _status = "";

    public StoreCandidate Candidate { get; } = c;
    public string Name => Candidate.Package.OriginalName;
    public string Inf => Candidate.Package.Inf;
    public string Provider => Candidate.Package.Provider;
    public string Class => Candidate.Package.Class;
    public string Version => Candidate.Package.Version;
    public DateTime? Date => Candidate.Package.Date;
    public long Size => Candidate.Size;
    public string Reason => Candidate.Reason switch
    {
        StoreReason.OlderVersion => "Older version",
        StoreReason.DeviceDisconnected => "Device not connected",
        _ => "Not used",
    };
    public string Detail => Candidate.Detail;
    public bool BootCritical => Candidate.Package.BootCritical;
    public bool IsChecked { get => _isChecked; set { if (SetProperty(ref _isChecked, value)) onChanged(); } }
    public string Status { get => _status; set => SetProperty(ref _status, value); }
}

/// <summary>Driver updates from Windows Update and from the manufacturer, installed drivers and cleanup of old drivers in the Driver Store</summary>
public sealed class DriversViewModel : PageViewModel
{
    private string _summary = "Click Check - Windows Update is asked for newer drivers for your hardware.";
    private bool _restorePoint = true;
    private volatile string _live = "";
    private VendorRowVm? _selectedVendor;
    private string _storeSummary = "Click Scan - the Driver Store is searched for older versions of drivers and drivers no connected device uses.";
    private bool _storeRestorePoint = true;
    private bool _storeBackup;

    public DriversViewModel()
    {
        CheckCommand = new AsyncCommand(CheckAsync, () => IsIdle);
        InstallCommand = new AsyncCommand(InstallAsync, () => IsIdle && Updates.Any(u => u.IsChecked));
        DeviceManagerCommand = new RelayCommand(() => Launch("devmgmt.msc"));
        OptionalUpdatesCommand = new RelayCommand(() => Launch("ms-settings:windowsupdate-optionalupdates"));
        VendorInstallCommand = new AsyncCommand(VendorInstallAsync, () => IsIdle && SelectedVendor?.UpdateAvailable == true);
        VendorPageCommand = new RelayCommand(() => { if (SelectedVendor is { } v) Launch(v.Offer.PageUrl); }, () => SelectedVendor is not null);
        StoreScanCommand = new AsyncCommand(StoreScanAsync, () => IsIdle);
        StoreRemoveCommand = new AsyncCommand(StoreRemoveAsync, () => IsIdle && Store.Any(r => r.IsChecked));
        StoreCheckOldCommand = new RelayCommand(() => { foreach (var r in Store) r.IsChecked = r.Candidate.Recommended; });
        StoreCheckNoneCommand = new RelayCommand(() => { foreach (var r in Store) r.IsChecked = false; });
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

    public ObservableCollection<VendorRowVm> Vendor { get; } = new();
    public VendorRowVm? SelectedVendor { get => _selectedVendor; set => SetProperty(ref _selectedVendor, value); }
    public ICommand VendorInstallCommand { get; }
    public ICommand VendorPageCommand { get; }

    public ObservableCollection<StoreRowVm> Store { get; } = new();
    public string StoreSummary { get => _storeSummary; private set => SetProperty(ref _storeSummary, value); }
    public bool StoreRestorePoint { get => _storeRestorePoint; set => SetProperty(ref _storeRestorePoint, value); }
    public bool StoreBackup { get => _storeBackup; set => SetProperty(ref _storeBackup, value); }
    public ICommand StoreScanCommand { get; }
    public ICommand StoreRemoveCommand { get; }
    public ICommand StoreCheckOldCommand { get; }
    public ICommand StoreCheckNoneCommand { get; }

    private static void Launch(string target)
    {
        try { Process.Start(new ProcessStartInfo(target) { UseShellExecute = true })?.Dispose(); }
        catch (Exception ex) { Dialogs.Error(ex.Message); }
    }

    private async Task CheckAsync()
    {
        Updates.Clear();
        Installed.Clear();
        Vendor.Clear();
        await RunBusyAsync("Asking Windows Update and the manufacturers for drivers…", async ct =>
        {
            var updatesTask = DriverUpdates.CheckAsync(ct);
            var installedTask = DriverUpdates.ListInstalledAsync(ct);
            var vendorTask = VendorDrivers.CheckAsync(ct);
            List<DriverUpdate> updates;
            try { updates = await updatesTask; }
            catch (InvalidOperationException ex) { updates = new(); Summary = ex.Message; }
            foreach (var u in updates.OrderBy(u => u.Class)) Updates.Add(new DriverUpdateRowVm(u, CommandManager.InvalidateRequerySuggested));
            var installed = await installedTask;
            foreach (var d in installed) Installed.Add(new InstalledDriverRowVm(d));
            List<VendorOffer> vendor;
            try { vendor = await vendorTask; }
            catch (InvalidOperationException) { vendor = new(); }
            foreach (var v in vendor) Vendor.Add(new VendorRowVm(v));
            SelectedVendor = Vendor.FirstOrDefault(v => v.UpdateAvailable) ?? Vendor.FirstOrDefault();
            int vendorNew = vendor.Count(v => v.UpdateAvailable);
            int old = Installed.Count(i => i.IsOld), unsigned = installed.Count(d => !d.Signed);
            if (updates.Count > 0 || Summary.StartsWith("Click"))
                Summary = (updates.Count == 0 ? "All drivers are up to date according to Windows Update." : $"Windows Update offers {updates.Count} newer {(updates.Count == 1 ? "driver" : "drivers")}.") +
                          $" Installed drivers: {installed.Count:N0}" + (old > 0 ? $", {old} older than 5 years" : "") + (unsigned > 0 ? $", {unsigned} not signed" : "") + "." +
                          (vendorNew > 0 ? $" The manufacturer has a newer graphics driver ({vendorNew}) - see From manufacturer." : "");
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
        if (RestorePoint && !await RestorePointAsync("Purgia - before driver updates", "Install the drivers", m => rp = m)) return;
        await RunBusyAsync("Installing drivers…", async ct =>
        {
            foreach (var r in rows) r.Status = "Waiting…";
            var (results, needsReboot, _) = await DriverUpdates.InstallAsync(rows.Select(r => r.Update.Id).ToList(), restorePoint: false, l => _live = l, ct);
            reboot = needsReboot;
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
                Process.Start(new ProcessStartInfo(SystemExe.Find("shutdown.exe"), "/r /t 5") { UseShellExecute = false, CreateNoWindow = true })?.Dispose();
        }
        else Dialogs.Info(msg);
    }

    /// <summary>The restore point was promised, so without it the user decides; false = stop</summary>
    private async Task<bool> RestorePointAsync(string description, string what, Action<string> done)
    {
        (bool Ok, string Message) point = (false, "");
        await RunBusyAsync("Creating a restore point…", async ct => point = await RestorePoints.CreateAsync(description, ct));
        if (point.Message.Length == 0) return false; // cancelled
        done(point.Message);
        return point.Ok || Dialogs.Confirm($"{point.Message}\n\n{what} without a restore point?", "Restore point");
    }

    private async Task VendorInstallAsync()
    {
        if (SelectedVendor is not { UpdateAvailable: true } row || row.Offer.DownloadUrl is not { } url) return;
        var o = row.Offer;
        if (!Dialogs.Confirm($"Download {o.Note} for {o.Gpu.Name} from NVIDIA and start its installer?\n\n" +
                             $"Installed: {o.Installed} -> new: {o.Latest}. The file comes only from NVIDIA's download server and is checked for NVIDIA's digital signature before it starts. " +
                             "The installer is NVIDIA's own - choose Express, or Custom with \"clean installation\". The screen may flicker while the driver is replaced. " +
                             "The previous driver stays in the Driver Store, so Device Manager can roll it back.", "Download driver"))
            return;
        string? file = null;
        bool verified = false; // also false when it is cancelled during the check
        FileStream? hold = null; // nobody can exchange the installer between the signature check and its start
        await RunBusyAsync("Downloading the driver from NVIDIA…", async ct =>
        {
            row.Status = "Downloading…";
            file = await VendorDrivers.DownloadAsync(url, (f, done) =>
            {
                var text = f > 0 ? $"Downloading {f:P0} ({ByteSize.Format(done)})" : $"Downloading {ByteSize.Format(done)}";
                _live = text;
                Application.Current?.Dispatcher.BeginInvoke(() => row.Status = text);
            }, ct);
            row.Status = "Checking signature…";
            hold = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read);
            var (ok, signer) = await VendorDrivers.VerifySignatureAsync(file, "NVIDIA Corporation", ct);
            if (!ok)
            {
                hold.Dispose();
                try { File.Delete(file); } catch (IOException) { } catch (UnauthorizedAccessException) { }
                row.Status = "Signature not valid - deleted";
                file = null;
                StatusText = "The downloaded file is not signed by NVIDIA, so it was deleted." + (signer.Length > 0 ? " Signer: " + signer : "");
                return;
            }
            verified = true;
            row.Status = "Installer started";
            StatusText = "NVIDIA installer started.";
        }, () => _live);
        using var held = hold;
        if (!verified || file is null) { if (StatusText.Contains("not signed")) Dialogs.Error(StatusText); return; }
        try { Process.Start(new ProcessStartInfo(file) { UseShellExecute = true })?.Dispose(); }
        catch (Exception ex) { Dialogs.Error("The installer could not be started: " + ex.Message); }
    }

    private void UpdateStoreSummary()
    {
        long sel = Store.Where(r => r.IsChecked).Sum(r => r.Size);
        StoreSummary = Store.Count == 0
            ? "Nothing to remove - every third-party driver in the Driver Store is the newest version or in use."
            : $"{Store.Count:N0} drivers can be removed ({ByteSize.Format(Store.Sum(r => r.Size))}) · selected {Store.Count(r => r.IsChecked):N0} ({ByteSize.Format(sel)})";
        CommandManager.InvalidateRequerySuggested();
    }

    private async Task StoreScanAsync()
    {
        if (!Admin.IsElevated)
        {
            if (Dialogs.Confirm("Reading the Driver Store needs administrator rights.\n\nRestart Purgia as administrator?"))
                if (Admin.RestartElevated()) Application.Current.Shutdown();
            return;
        }
        Store.Clear();
        await RunBusyAsync("Reading the Driver Store…", async ct =>
        {
            var list = await DriverStore.ScanAsync(ct);
            foreach (var c in list) Store.Add(new StoreRowVm(c, () => UpdateStoreSummary()));
            UpdateStoreSummary();
            StatusText = "Scan finished.";
        });
    }

    private async Task StoreRemoveAsync()
    {
        if (!Admin.IsElevated) return;
        var rows = Store.Where(r => r.IsChecked).ToList();
        bool boot = rows.Any(r => r.BootCritical);
        bool risky = rows.Any(r => r.Candidate.Reason != StoreReason.OlderVersion);
        if (!Dialogs.Confirm($"Remove {rows.Count:N0} drivers ({ByteSize.Format(rows.Sum(r => r.Size))}) from the Driver Store?\n\n" +
                             "Windows itself refuses to remove a driver that a connected device uses. " +
                             (risky ? "Drivers of devices that are not connected are installed again from Windows Update when the device is plugged in; some devices may need the driver from the manufacturer. " : "") +
                             (boot ? "\nSome of the selected drivers are needed to start Windows on some hardware (storage controllers) - remove them only if you are sure. " : "") +
                             (StoreRestorePoint ? "\nA restore point is created first." : ""), "Remove drivers"))
            return;
        string? backup = null;
        if (StoreBackup)
        {
            backup = Dialogs.PickFolder(null, "Folder for the driver backup");
            if (backup is null) return;
            backup = Path.Combine(backup, $"Purgia drivers {DateTime.Now:yyyy-MM-dd HHmm}");
        }
        int ok = 0;
        bool reboot = false;
        string? rp = null;
        if (StoreRestorePoint && !await RestorePointAsync("Purgia - before removing drivers", "Remove the drivers", m => rp = m)) return;
        await RunBusyAsync("Removing drivers…", async ct =>
        {
            foreach (var r in rows)
            {
                ct.ThrowIfCancellationRequested();
                _live = r.Name;
                r.Status = "Removing…";
                var (done, needsReboot, message) = await DriverStore.RemoveAsync(r.Candidate, backup, ct);
                r.Status = done ? "✓ Removed" : "Kept: " + message;
                if (done) { ok++; r.IsChecked = false; }
                reboot |= needsReboot;
            }
            foreach (var r in rows.Where(r => r.Status.StartsWith('✓'))) Store.Remove(r);
            UpdateStoreSummary();
            StatusText = $"Removed {ok:N0} of {rows.Count:N0} drivers.";
            LiveLog.Done(StatusText);
        }, () => _live);
        Dialogs.Info(StatusText + (rp is null ? "" : "\n" + rp) + (backup is null || ok == 0 ? "" : "\nBackup: " + backup + " (reinstall with right click on the .inf -> Install)") +
                     (reboot ? "\n\nRestart Windows to finish." : ""));
    }
}
