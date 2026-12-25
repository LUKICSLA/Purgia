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

/// <summary>Installed programs: uninstall with leftover cleanup, batch uninstall, force removal, install with tracking</summary>
public sealed partial class AppsViewModel : PageViewModel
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
            Dialogs.Open("ms-settings:appsfeatures");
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
}
