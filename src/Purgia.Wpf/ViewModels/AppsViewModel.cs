using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Windows.Data;
using System.Windows.Input;
using Purgia.Core.IO;
using Purgia.Core.SystemTools;
using Purgia.Core.Util;
using Purgia.Wpf.Mvvm;
using Purgia.Wpf.Services;

namespace Purgia.Wpf.ViewModels;

public sealed class AppRowVm(InstalledApp app, InstallTrace? trace, Action onChanged) : ObservableObject
{
    private bool _isChecked;

    public InstalledApp App { get; } = app;
    public InstallTrace? Trace { get; } = trace;
    public string Name => App.Name;
    public string Publisher => App.Publisher;
    public string Version => App.Version;
    public DateTime? InstallDate => App.InstallDate;
    public string InstallDateText => App.InstallDate?.ToString("d MMM yyyy") ?? "";
    public long Size => App.SizeBytes;
    public string SizeText => App.SizeBytes > 0 ? ByteSize.Format(App.SizeBytes) : "";
    public string Scope => App.PerUser ? "user" : App.Is32Bit ? "all users (32-bit)" : "all users";
    public bool IsChecked { get => _isChecked; set { if (SetProperty(ref _isChecked, value)) onChanged(); } }
    public string Note => App.UninstallerMissing ? "Uninstaller missing - use Force removal" : Trace is not null ? "Tracked install" : "";
    public bool NoteIsWarning => App.UninstallerMissing;
}

public sealed class LeftoverRowVm(Leftover item, Action onChanged) : ObservableObject
{
    private bool _isChecked = item.Confidence == LeftoverConfidence.High;

    public Leftover Item { get; } = item;
    public bool IsChecked { get => _isChecked; set { if (SetProperty(ref _isChecked, value)) onChanged(); } }
    public string Kind => Item.Kind switch
    {
        LeftoverKind.Folder => "Folder",
        LeftoverKind.File => "File",
        LeftoverKind.RegistryKey => "Registry key",
        LeftoverKind.RegistryValue => "Registry value",
        LeftoverKind.Service => "Service",
        _ => "Scheduled task",
    };
    public string Location => Item.ValueName is null ? Item.Path : $"{Item.Path}  ->  {Item.ValueName}";
    public string Reason => Item.Reason;
    public string Confidence => Item.Confidence == LeftoverConfidence.High ? "Sure" : "Likely";
    public bool IsSure => Item.Confidence == LeftoverConfidence.High;
    public long Size => Item.Size;
    public string SizeText => Item.Size > 0 ? ByteSize.Format(Item.Size) : "";
}

public sealed class BrowserExtensionRowVm(BrowserExtension ext)
{
    public BrowserExtension Ext { get; } = ext;
    public string Browser => Ext.Profile.Length > 0 ? $"{Ext.Browser} - {Ext.Profile}" : Ext.Browser;
    public string Name => Ext.Name;
    public string Version => Ext.Version;
    public string State => Ext.Enabled ? "On" : "Off";
    public string Flags => string.Join(", ", new[]
    {
        Ext.AllSites ? "reads all websites" : "", Ext.OutsideStore ? (Ext.IsFirefox ? "not signed" : "not from the store") : "", Ext.Managed ? "installed by a policy" : "",
    }.Where(f => f.Length > 0));
    public bool Suspicious => Ext.AllSites && Ext.OutsideStore;
    public long Size => Ext.Size;
    public string SizeText => Ext.Size > 0 ? ByteSize.Format(Ext.Size) : "";
    public string Description => Ext.Description;
}

public sealed class TraceRowVm(InstallTrace trace, InstalledApp? app)
{
    public InstallTrace Trace { get; } = trace;
    public InstalledApp? App { get; } = app;
    public string Name => Trace.Name;
    public string DateText => Trace.CreatedUtc.ToLocalTime().ToString("d MMM yyyy HH:mm");
    public string Contents
    {
        get
        {
            var parts = new List<string>();
            void Add(LeftoverKind k, string one, string many) { int n = Trace.Count(k); if (n > 0) parts.Add($"{n} {(n == 1 ? one : many)}"); }
            Add(LeftoverKind.Folder, "folder", "folders");
            Add(LeftoverKind.File, "file", "files");
            Add(LeftoverKind.RegistryKey, "registry key", "registry keys");
            Add(LeftoverKind.RegistryValue, "startup value", "startup values");
            Add(LeftoverKind.Service, "service", "services");
            Add(LeftoverKind.Task, "task", "tasks");
            return parts.Count == 0 ? "nothing recorded" : string.Join(", ", parts);
        }
    }
    public string State => App is not null ? "Installed" : "Not installed any more";
}

/// <summary>Installed programs: uninstall with leftover cleanup, batch uninstall, force removal, install with tracking</summary>
public sealed class AppsViewModel : PageViewModel
{
    private string _search = "";
    private AppRowVm? _selected;
    private TraceRowVm? _selectedTrace;
    private string _summary = "";
    private string _leftoverTitle = "";
    private string _leftoverSummary = "";
    private bool _silent;
    private bool _restorePoint = true;
    private bool _secureLeftovers;
    private BrowserExtensionRowVm? _selectedExtension;
    private string _extensionSummary = "Click Scan to list the extensions of Chrome, Edge, Brave, Vivaldi, Opera and Firefox.";
    private volatile string _live = "";
    private readonly List<InstallTrace> _tracesToForget = new();
    private int _keptLeftovers;

    public AppsViewModel()
    {
        View = CollectionViewSource.GetDefaultView(Items);
        View.Filter = o => o is AppRowVm a && Matches(a);
        RefreshCommand = new RelayCommand(Load, () => IsIdle);
        UninstallCommand = new AsyncCommand(UninstallAsync, () => IsIdle && !HasLeftovers && (Items.Any(i => i.IsChecked) || Selected is not null));
        ForceCommand = new AsyncCommand(ForceAsync, () => IsIdle && !HasLeftovers && Selected is not null);
        TrackInstallCommand = new AsyncCommand(TrackInstallAsync, () => IsIdle && !HasLeftovers);
        RemoveTracedCommand = new AsyncCommand(RemoveTracedAsync, () => IsIdle && !HasLeftovers && SelectedTrace is not null);
        ForgetTraceCommand = new RelayCommand(ForgetTrace, () => IsIdle && SelectedTrace is not null);
        FindOldCommand = new AsyncCommand(FindOldAsync, () => IsIdle && !HasLeftovers);
        ScanExtensionsCommand = new AsyncCommand(ScanExtensionsAsync, () => IsIdle);
        OpenExtensionCommand = new RelayCommand(OpenExtension, () => SelectedExtension is not null);
        RemoveExtensionCommand = new RelayCommand(RemoveExtension, () => SelectedExtension is { Ext.IsFirefox: true });
        DeleteLeftoversCommand = new AsyncCommand(DeleteLeftoversAsync, () => IsIdle && Leftovers.Any(l => l.IsChecked));
        KeepLeftoversCommand = new RelayCommand(CloseLeftovers, () => IsIdle);
        CheckSureCommand = new RelayCommand(() => { foreach (var l in Leftovers) l.IsChecked = l.IsSure; });
        CheckAllCommand = new RelayCommand(() => { foreach (var l in Leftovers) l.IsChecked = true; });
        ShowLocationCommand = new RelayCommand(() =>
        {
            if (Selected?.App.InstallLocation is { Length: > 0 } p && Directory.Exists(p)) Dialogs.OpenFolder(p);
            else Dialogs.Info("The program does not specify an installation folder.");
        }, () => Selected is not null);
        OpenWindowsAppsCommand = new RelayCommand(() =>
        {
            try { Process.Start(new ProcessStartInfo("ms-settings:appsfeatures") { UseShellExecute = true })?.Dispose(); }
            catch (Exception ex) { Dialogs.Error(ex.Message); }
        });
    }

    public override string Title => "Applications";
    public override string Glyph => "\uE71D"; // all apps

    public ObservableCollection<AppRowVm> Items { get; } = new();
    public ICollectionView View { get; }
    public ObservableCollection<TraceRowVm> Traces { get; } = new();
    public ObservableCollection<LeftoverRowVm> Leftovers { get; } = new();
    public ObservableCollection<BrowserExtensionRowVm> Extensions { get; } = new();
    public BrowserExtensionRowVm? SelectedExtension { get => _selectedExtension; set { if (SetProperty(ref _selectedExtension, value)) CommandManager.InvalidateRequerySuggested(); } }
    public string ExtensionSummary { get => _extensionSummary; private set => SetProperty(ref _extensionSummary, value); }
    public bool RestorePoint { get => _restorePoint; set => SetProperty(ref _restorePoint, value); }
    public string[] ScanModes { get; } = { "Fast scan", "Deep scan (also the whole registry)" };
    public int ScanIndex { get; set; }
    private ScanDepth Depth => ScanIndex == 1 ? ScanDepth.Deep : ScanDepth.Fast;
    public bool SecureLeftovers { get => _secureLeftovers; set => SetProperty(ref _secureLeftovers, value); }
    public ICommand FindOldCommand { get; }
    public ICommand ScanExtensionsCommand { get; }
    public ICommand OpenExtensionCommand { get; }
    public ICommand RemoveExtensionCommand { get; }

    public string Search { get => _search; set { if (SetProperty(ref _search, value)) { View.Refresh(); UpdateSummary(); } } }
    public AppRowVm? Selected { get => _selected; set { if (SetProperty(ref _selected, value)) CommandManager.InvalidateRequerySuggested(); } }
    public TraceRowVm? SelectedTrace { get => _selectedTrace; set { if (SetProperty(ref _selectedTrace, value)) CommandManager.InvalidateRequerySuggested(); } }
    public string Summary { get => _summary; private set => SetProperty(ref _summary, value); }
    public bool Silent { get => _silent; set => SetProperty(ref _silent, value); }
    public bool HasLeftovers => Leftovers.Count > 0;
    public string LeftoverTitle { get => _leftoverTitle; private set => SetProperty(ref _leftoverTitle, value); }
    public string LeftoverSummary { get => _leftoverSummary; private set => SetProperty(ref _leftoverSummary, value); }

    public ICommand RefreshCommand { get; }
    public ICommand UninstallCommand { get; }
    public ICommand ForceCommand { get; }
    public ICommand TrackInstallCommand { get; }
    public ICommand RemoveTracedCommand { get; }
    public ICommand ForgetTraceCommand { get; }
    public ICommand DeleteLeftoversCommand { get; }
    public ICommand KeepLeftoversCommand { get; }
    public ICommand CheckSureCommand { get; }
    public ICommand CheckAllCommand { get; }
    public ICommand ShowLocationCommand { get; }
    public ICommand OpenWindowsAppsCommand { get; }

    /// <summary>Refresh when returning to the page</summary>
    public override void OnActivated() { if (!HasLeftovers && IsIdle) Load(); }

    private bool Matches(AppRowVm a) =>
        string.IsNullOrWhiteSpace(_search) ||
        a.Name.Contains(_search, StringComparison.CurrentCultureIgnoreCase) ||
        a.Publisher.Contains(_search, StringComparison.CurrentCultureIgnoreCase);

    private void Load()
    {
        var keep = Selected?.App.KeyId;
        var traces = InstallTracer.LoadAll();
        var apps = InstalledApps.List();
        Items.Clear();
        foreach (var a in apps) Items.Add(new AppRowVm(a, InstallTracer.Match(traces, a), OnChecked));
        Selected = Items.FirstOrDefault(i => i.App.KeyId == keep);
        Traces.Clear();
        foreach (var t in traces)
            Traces.Add(new TraceRowVm(t, apps.FirstOrDefault(a => t.UninstallKeys.Any(k => k.Equals(a.KeyId, StringComparison.OrdinalIgnoreCase)))));
        UpdateSummary();
    }

    private void OnChecked() { UpdateSummary(); CommandManager.InvalidateRequerySuggested(); }

    private void UpdateSummary()
    {
        var visible = Items.Where(Matches).ToList();
        int marked = Items.Count(i => i.IsChecked);
        Summary = $"{visible.Count} programs · {ByteSize.Format(visible.Sum(a => a.Size))} in total (as reported by installers)" +
                  (marked > 0 ? $" · {marked} marked for uninstall" : "");
    }

    private static string AdminTip => Admin.IsElevated ? "" :
        "\n\nTip: run Purgia as administrator first - leftovers in Program Files, services and settings for all users can only be removed then.";

    // ------------------------------------------------------------------ uninstall

    private async Task UninstallAsync()
    {
        var rows = Items.Where(i => i.IsChecked).ToList();
        if (rows.Count == 0 && Selected is { } s) rows.Add(s);
        if (rows.Count == 0) return;
        var missing = rows.Where(r => r.App.UninstallerMissing).ToList();
        if (missing.Count > 0)
        {
            Dialogs.Info($"The uninstaller of {string.Join(", ", missing.Select(m => m.Name))} no longer exists. Use Force removal for {(missing.Count == 1 ? "it" : "them")}.");
            rows = rows.Except(missing).ToList();
            if (rows.Count == 0) return;
        }
        var names = string.Join("\n", rows.Select(r => "  " + r.Name));
        if (!Dialogs.Confirm($"Uninstall {(rows.Count == 1 ? "this program" : $"these {rows.Count} programs")}?\n\n{names}\n\n" +
                             (rows.Count > 1 ? "The uninstallers run one after another. " : "") +
                             (Silent ? "Programs that support it are removed silently; the others show their uninstaller. " : "Each program's own uninstaller opens - follow it. ") +
                             "Afterwards Purgia looks for what they left behind and shows it before anything is deleted." + AdminTip, "Uninstall"))
            return;

        if (!await RestorePointAsync($"Purgia - before uninstalling {(rows.Count == 1 ? rows[0].Name : $"{rows.Count} programs")}")) return;
        var found = new List<Leftover>();
        var done = new List<AppRowVm>();
        foreach (var row in rows)
        {
            bool waited = false;
            await RunBusyAsync($"Uninstalling {row.Name}... (Cancel stops waiting)", async ct =>
            {
                await AppUninstaller.RunAsync(row.App, Silent, l => _live = l, ct);
                waited = true;
            }, () => _live);
            bool gone = !InstalledApps.StillInstalled(row.App);
            if (gone) ActivityStore.Count(ActivityCounter.ProgramsRemoved);
            if (!gone &&
                !Dialogs.Confirm($"{row.Name} still appears to be installed{(waited ? "" : " (Purgia stopped waiting)")}. The uninstaller may have been cancelled or may still be running.\n\nLook for its leftovers anyway?", "Uninstall"))
                continue;
            done.Add(row);
        }
        if (done.Count == 0) { Load(); return; }

        bool searched = false;
        await RunBusyAsync("Looking for leftovers...", async ct =>
        {
            var installed = InstalledApps.List();
            foreach (var row in done)
            {
                var others = Core.SystemTools.Leftovers.OtherAppPaths(installed, row.App);
                var target = LeftoverTarget.FromApp(row.App, row.Trace);
                found.AddRange(await Core.SystemTools.Leftovers.ScanAsync(target, others, l => _live = l, ct, Depth));
            }
            searched = true;
        }, () => _live);
        if (!searched) { SearchStopped(); return; }
        RememberTraces(done.Select(r => r.Trace));
        ShowLeftovers(done.Count == 1 ? $"Leftovers of {done[0].Name}" : $"Leftovers of {done.Count} programs", found);
    }

    private async Task ForceAsync()
    {
        if (Selected is not { } row) return;
        if (!Dialogs.Confirm($"Force removal of {row.Name}?\n\n" +
                             "Use it only when the normal uninstall does not work or the uninstaller is missing. The program's uninstaller is not run: " +
                             "Purgia closes the program, then finds its folders, shortcuts, registry entries, services and tasks - including the uninstall entry - " +
                             "and shows them before anything is deleted." + AdminTip, "Force removal"))
            return;
        if (!await RestorePointAsync($"Purgia - before removing {row.Name}")) return;
        var found = new List<Leftover>();
        bool searched = false;
        await RunBusyAsync($"Looking for everything that belongs to {row.Name}...", async ct =>
        {
            await Task.Run(() => CloseProcessesIn(row.App.InstallLocation, ct), ct);
            var others = Core.SystemTools.Leftovers.OtherAppPaths(InstalledApps.List(), row.App);
            found = await Core.SystemTools.Leftovers.ScanAsync(LeftoverTarget.FromApp(row.App, row.Trace), others, l => _live = l, ct, Depth);
            searched = true;
        }, () => _live);
        if (!searched) { SearchStopped(); return; }
        RememberTraces([row.Trace]);
        ShowLeftovers($"Everything found for {row.Name}", found);
    }

    /// <summary>Creates a restore point when asked; false = the user stopped</summary>
    private async Task<bool> RestorePointAsync(string description)
    {
        if (!RestorePoint) return true;
        (bool Ok, string Message) r = (false, "");
        await RunBusyAsync("Creating a restore point...", async ct => r = await RestorePoints.CreateAsync(description, ct));
        if (r.Ok) { StatusText = r.Message; return true; }
        return r.Message.Length > 0 && Dialogs.Confirm(r.Message + "\n\nContinue without a restore point?", "Restore point");
    }

    /// <summary>From the Explorer context menu: uninstall the program the exe or shortcut belongs to</summary>
    public async Task UninstallForPathAsync(string file)
    {
        if (!IsIdle) return;
        Load();
        var owner = AppUninstaller.FindOwner(Items.Select(i => i.App).ToList(), file);
        if (owner is null)
        {
            Dialogs.Info($"No installed program owns\n{file}\n\nIt may be a portable program - delete its folder, or use Find old leftovers.", "Uninstall with Purgia");
            return;
        }
        var row = Items.First(i => i.App.KeyId == owner.KeyId);
        Search = "";
        foreach (var i in Items) i.IsChecked = false;
        Selected = row;
        if (row.App.UninstallerMissing) await ForceAsync();
        else await UninstallAsync();
    }

    private async Task FindOldAsync()
    {
        if (!Dialogs.Confirm("Look for leftovers of programs uninstalled earlier?\n\n" +
                             "Purgia looks for program and data folders no installed program uses (data folders only when unused for half a year), " +
                             "settings that point only to deleted folders and broken shortcuts. Nothing is deleted before you confirm the list.", "Find old leftovers"))
            return;
        List<Leftover>? found = null;
        await RunBusyAsync("Looking for leftovers of uninstalled programs...", async ct =>
            found = await Core.SystemTools.Leftovers.FindOldAsync(InstalledApps.List(), l => _live = l, ct), () => _live);
        if (found is null) return;
        RememberTraces([]);
        ShowLeftovers("Leftovers of programs uninstalled earlier", found);
    }

    // ------------------------------------------------------------------ browser extensions

    private async Task ScanExtensionsAsync()
    {
        Extensions.Clear();
        List<BrowserExtension>? list = null;
        await RunBusyAsync("Reading browser extensions...", async ct => list = await Task.Run(() => BrowserExtensions.List(ct), ct));
        if (list is null) { ExtensionSummary = "The search did not finish."; return; }
        foreach (var e in list) Extensions.Add(new BrowserExtensionRowVm(e));
        int risky = Extensions.Count(e => e.Suspicious), off = Extensions.Count(e => e.State == "Off");
        ExtensionSummary = list.Count == 0 ? "No browser extensions found." :
            $"{list.Count} extensions in {list.Select(e => e.Browser).Distinct().Count()} browsers" + (off > 0 ? $", {off} turned off" : "") +
            (risky > 0 ? $". {risky} can read every website and do not come from the store - remove them unless you know them." : ".");
    }

    private void OpenExtension()
    {
        if (SelectedExtension?.Ext is not { } e) return;
        try
        {
            if (!BrowserExtensions.OpenInBrowser(e)) Dialogs.Info($"{e.Browser} was not found. Open {e.PageUrl} in it to manage the extension.");
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) { Dialogs.Error(ex.Message); }
    }

    private void RemoveExtension()
    {
        if (SelectedExtension?.Ext is not { IsFirefox: true } e) return;
        if (!Dialogs.Confirm($"Remove the Firefox add-on {e.Name}?\n\nThe add-on file goes to the Recycle Bin and Firefox forgets the add-on at the next start. Firefox must be closed.", "Remove add-on"))
            return;
        var (ok, msg) = BrowserExtensions.RemoveFirefox(e);
        if (ok) { Extensions.Remove(SelectedExtension!); StatusText = msg; }
        else Dialogs.Info(msg);
    }

    /// <summary>Closes programs running from the folder (politely, like clicking X)</summary>
    private static void CloseProcessesIn(string folder, CancellationToken ct)
    {
        if (folder.Length < 4 || !Directory.Exists(folder)) return;
        var names = new List<string>();
        foreach (var p in Process.GetProcesses())
            using (p)
            {
                try { if (p.MainModule?.FileName is { } f && PathSafety.IsSameOrUnder(f, folder)) names.Add(p.ProcessName); }
                catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or NotSupportedException) { }
            }
        if (names.Count > 0) AppCloser.CloseGracefully(names, TimeSpan.FromSeconds(10), ct);
    }

    // ------------------------------------------------------------------ install with tracking

    private async Task TrackInstallAsync()
    {
        if (Dialogs.OpenFile("Installers (*.exe;*.msi)|*.exe;*.msi", "Installer to run with tracking") is not { } installer) return;
        if (!Dialogs.Confirm($"Install with tracking:\n{installer}\n\n" +
                             "Purgia notes the current state of program folders, shortcuts, registry, services and tasks, runs the installer and compares the state afterwards. " +
                             "Later the program can be removed completely, including everything the installation added.\n\n" +
                             "Do not install or uninstall anything else meanwhile.", "Install with tracking"))
            return;

        InstallTracer.Snapshot? before = null;
        bool ran = false;
        await RunBusyAsync("Noting the current state...", async ct =>
        {
            before = await InstallTracer.TakeAsync(ct);
            _live = "Running the installer";
            await InstallTracer.RunInstallerAsync(installer, l => _live = l, ct);
            ran = true;
        }, () => _live);
        if (before is null) return;
        if (!ran && !Dialogs.Confirm("Purgia stopped waiting for the installer. Record what has changed so far?", "Install with tracking")) return;
        if (ran && !Dialogs.Confirm("The installer has finished.\n\nIf the program asked to restart or is still being set up, finish that first. Record the changes now?", "Install with tracking"))
            return;

        InstallTrace? trace = null;
        await RunBusyAsync("Recording what the installation added...", async ct =>
        {
            var after = await InstallTracer.TakeAsync(ct);
            var apps = InstalledApps.List();
            var trace0 = InstallTracer.Diff(before, after, Path.GetFileNameWithoutExtension(installer), installer);
            var app = apps.FirstOrDefault(a => trace0.UninstallKeys.Any(k => k.Equals(a.KeyId, StringComparison.OrdinalIgnoreCase)));
            if (app is not null) trace0.Name = app.Name;
            InstallTracer.Save(trace0);
            trace = trace0;
        });
        if (trace is null) return;
        Load();
        Dialogs.Info($"Recorded the installation of {trace.Name}: " +
                     $"{trace.Count(LeftoverKind.Folder)} folders, {trace.Count(LeftoverKind.File)} files, {trace.Count(LeftoverKind.RegistryKey)} registry keys, " +
                     $"{trace.Count(LeftoverKind.Service)} services and {trace.Count(LeftoverKind.Task)} tasks." +
                     (trace.UninstallKeys.Count == 0 ? "\n\nThe installer created no uninstall entry - remove it later on the Tracked installs tab." :
                         "\n\nWhen you uninstall it, everything recorded is offered for removal too."));
    }

    private async Task RemoveTracedAsync()
    {
        if (SelectedTrace is not { } t) return;
        if (t.App is not null)
        {
            if (Dialogs.Confirm($"{t.Name} is still installed. Uninstall it normally first? Its tracked changes are included afterwards.\n\n" +
                                "Choose No to remove everything without running its uninstaller (force removal).", "Remove tracked install"))
            {
                foreach (var i in Items) i.IsChecked = i.App.KeyId == t.App.KeyId;
                await UninstallAsync();
                return;
            }
        }
        else if (!Dialogs.Confirm($"Remove everything the installation of {t.Name} added?\n\nThe list is shown before anything is deleted." + AdminTip, "Remove tracked install"))
            return;

        List<Leftover>? found = null;
        await RunBusyAsync($"Looking for what {t.Name} added...", async ct =>
        {
            var installed = InstalledApps.List();
            var target = t.App is not null ? LeftoverTarget.FromApp(t.App, t.Trace) : new LeftoverTarget { Name = t.Name, Trace = t.Trace };
            found = await Core.SystemTools.Leftovers.ScanAsync(target, Core.SystemTools.Leftovers.OtherAppPaths(installed, t.App), l => _live = l, ct, Depth);
        }, () => _live);
        if (found is null) return;
        RememberTraces([t.Trace]);
        ShowLeftovers($"What the installation of {t.Name} added", found);
    }

    private void ForgetTrace()
    {
        if (SelectedTrace is not { } t) return;
        if (!Dialogs.Confirm($"Forget the tracked installation of {t.Name}? Nothing on the PC changes.", "Forget")) return;
        InstallTracer.Delete(t.Trace);
        Load();
    }

    // ------------------------------------------------------------------ leftovers

    private void ShowLeftovers(string title, List<Leftover> found)
    {
        Leftovers.Clear();
        var exclusions = new PathFilter(App.Settings.Exclusions);
        _keptLeftovers = found.RemoveAll(l => Core.SystemTools.Leftovers.WhyKept(l, exclusions) is not null);
        if (found.Count == 0 && _keptLeftovers > 0)
        {
            CloseLeftovers(); // the record of a tracked install stays, the exclusion may be removed later
            StatusText = "Only leftovers excluded in Settings were found.";
            Dialogs.Info($"{title}: only files and folders excluded in Settings are left. Purgia keeps them.");
            return;
        }
        if (found.Count == 0)
        {
            ForgetTraces();
            Load();
            StatusText = "No leftovers found.";
            Dialogs.Info($"{title}: nothing was left behind.");
            return;
        }
        foreach (var l in found) Leftovers.Add(new LeftoverRowVm(l, UpdateLeftoverSummary));
        SecureLeftovers = App.Settings.SecureDeleteAll;
        LeftoverTitle = title;
        OnPropertyChanged(nameof(HasLeftovers));
        UpdateLeftoverSummary();
        CommandManager.InvalidateRequerySuggested();
    }

    private void UpdateLeftoverSummary()
    {
        var marked = Leftovers.Where(l => l.IsChecked).ToList();
        int needAdmin = marked.Count(l => l.Item.RequiresAdmin);
        LeftoverSummary = $"{Leftovers.Count} found, {marked.Count} selected ({ByteSize.Format(marked.Sum(l => l.Size))})" +
                          (needAdmin > 0 && !Admin.IsElevated ? $" · {needAdmin} need administrator rights" : "") +
                          (_keptLeftovers > 0 ? $" · {_keptLeftovers} kept, excluded in Settings" : "");
        CommandManager.InvalidateRequerySuggested();
    }

    private async Task DeleteLeftoversAsync()
    {
        var marked = Leftovers.Where(l => l.IsChecked).Select(l => l.Item).ToList();
        var secure = SecureLeftovers ? Purgia.Core.IO.WipeMethods.Get(App.Settings.SecureDeleteAll ? App.Settings.SecureDeleteWipe : "nist") : null;
        if (!Dialogs.Confirm($"Remove {marked.Count} selected {(marked.Count == 1 ? "item" : "items")}?\n\n" +
                             (secure is null ? "Files and folders go to the Recycle Bin" : $"Files and folders are overwritten ({secure.Display}) and cannot be recovered") +
                             ", registry entries are backed up first (Registry > Backups restores them).", "Remove leftovers"))
            return;
        App.ReloadSettings(); // another window may have added an exclusion
        Core.SystemTools.Leftovers.Removal? r = null;
        await RunBusyAsync("Removing leftovers...", async ct =>
        {
            r = await Core.SystemTools.Leftovers.RemoveAsync(marked, new PathFilter(App.Settings.Exclusions), l => { _live = l; LiveLog.Info(l); }, ct, secure);
            LiveLog.Done($"Removed {r.Removed} leftovers");
        }, () => _live);
        var gone = marked.Where(l => l.Kind is LeftoverKind.Folder or LeftoverKind.File && !File.Exists(l.Path) && !Directory.Exists(l.Path)).ToList();
        App.AddStats(gone.Where(l => secure is not null || !Purgia.Core.IO.Deleter.StaysInRecycleBin(l.Path)).Sum(l => l.Size), gone.Count); // also after a cancel
        if (r is null) return;
        StatusText = $"Removed {r.Removed} leftovers ({ByteSize.Format(r.Bytes)})" + (r.Failed > 0 ? $", {r.Failed} could not be removed." : ".");
        if (r.Failed > 0)
            Dialogs.Info(StatusText + "\n\n" + string.Join("\n", r.Errors.Take(8)) + (r.Errors.Count > 8 ? "\n..." : "") +
                         (Admin.IsElevated ? "\n\nSome items are in use - close the programs or restart and try again." : "\n\nRun Purgia as administrator and use Force removal to remove the rest."));
        if (r.Failed == 0) ForgetTraces();
        CloseLeftovers();
    }

    /// <summary>Records of tracked installs that are no longer needed once these leftovers are removed</summary>
    private void RememberTraces(IEnumerable<InstallTrace?> traces)
    {
        _tracesToForget.Clear();
        _tracesToForget.AddRange(traces.OfType<InstallTrace>());
    }

    /// <summary>A cancelled search says nothing about what was left behind</summary>
    private void SearchStopped()
    {
        var status = StatusText;
        Load();
        StatusText = status + " The search for leftovers did not finish - Find old leftovers looks for them again.";
    }

    private void ForgetTraces()
    {
        foreach (var t in _tracesToForget) InstallTracer.Delete(t);
        _tracesToForget.Clear();
    }

    private void CloseLeftovers()
    {
        Leftovers.Clear();
        _tracesToForget.Clear();
        OnPropertyChanged(nameof(HasLeftovers));
        Load();
        CommandManager.InvalidateRequerySuggested();
    }
}
