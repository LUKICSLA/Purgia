using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Input;
using Purgia.Core.SystemTools;
using Purgia.Wpf.Mvvm;
using Purgia.Wpf.Services;

namespace Purgia.Wpf.ViewModels;

public sealed class MainViewModel : ObservableObject
{
    private PageViewModel _currentPage;

    public MainViewModel()
    {
        LiveLog = new LiveLogViewModel();
        Dashboard = new DashboardViewModel(this);
        Cleaner = new CleanerViewModel();
        Analyzer = new AnalyzerViewModel();
        LargeFiles = new LargeFilesViewModel();
        Duplicates = new DuplicatesViewModel();
        DownloadsTidy = new DownloadsTidyViewModel();
        Compression = new CompressionViewModel();
        InstallerCache = new InstallerCacheViewModel();
        CloudFiles = new CloudFilesViewModel();
        FolderMover = new FolderMoverViewModel();
        PhotoPrivacy = new PhotoPrivacyViewModel();
        EmptyFolders = new EmptyFoldersViewModel();
        Projects = new ProjectsViewModel();
        Registry = new RegistryViewModel();
        Startup = new StartupViewModel();
        Performance = new PerformanceViewModel();
        Memory = new MemoryViewModel();
        SecureErase = new SecureEraseViewModel();
        Apps = new AppsViewModel();
        Health = new HealthViewModel();
        Updates = new UpdatesViewModel();
        Drivers = new DriversViewModel();
        Recovery = new RecoveryViewModel();
        PreviousVersions = new PreviousVersionsViewModel();
        DeletionHistory = new DeletionHistoryViewModel(OpenInRecovery);
        UnsavedWork = new UnsavedWorkViewModel();
        Defrag = new DefragViewModel();
        SurfaceScan = new SurfaceScanViewModel();
        Tools = new ToolsViewModel();

        Pages = new ObservableCollection<PageViewModel>
        {
            Dashboard, Cleaner, Registry, Startup, Performance, Memory, Apps, Updates, Drivers, Analyzer, LargeFiles, Duplicates, DownloadsTidy, Compression, InstallerCache, CloudFiles, FolderMover, PhotoPrivacy, EmptyFolders, Projects, Recovery, PreviousVersions, DeletionHistory, UnsavedWork, Defrag, SecureErase, Health, SurfaceScan, Tools,
        };
        _currentPage = Dashboard;

        RestartAsAdminCommand = new RelayCommand(RestartAsAdmin, () => !IsAdmin);
        InstallAppUpdateCommand = new AsyncCommand(InstallAppUpdateAsync, () => !_updating);
        DismissAppUpdateCommand = new RelayCommand(() => AppUpdateVersion = null);
        OpenSettingsCommand = new RelayCommand(OpenSettings);
        WhatsNewCommand = new RelayCommand(App.ShowReleaseNotes);
        HelpCommand = new RelayCommand(() => Help.HelpWindow.Open(Application.Current.MainWindow, CurrentPage.HelpId));
    }

    public LiveLogViewModel LiveLog { get; }
    public DashboardViewModel Dashboard { get; }
    public CleanerViewModel Cleaner { get; }
    public AnalyzerViewModel Analyzer { get; }
    public LargeFilesViewModel LargeFiles { get; }
    public DuplicatesViewModel Duplicates { get; }
    public DownloadsTidyViewModel DownloadsTidy { get; }
    public CompressionViewModel Compression { get; }
    public InstallerCacheViewModel InstallerCache { get; }
    public CloudFilesViewModel CloudFiles { get; }
    public FolderMoverViewModel FolderMover { get; }
    public PhotoPrivacyViewModel PhotoPrivacy { get; }
    public EmptyFoldersViewModel EmptyFolders { get; }
    public ProjectsViewModel Projects { get; }
    public RegistryViewModel Registry { get; }
    public StartupViewModel Startup { get; }
    public AppsViewModel Apps { get; }
    public HealthViewModel Health { get; }
    public UpdatesViewModel Updates { get; }
    public DriversViewModel Drivers { get; }
    public PerformanceViewModel Performance { get; }
    public MemoryViewModel Memory { get; }
    public SecureEraseViewModel SecureErase { get; }
    public RecoveryViewModel Recovery { get; }
    public PreviousVersionsViewModel PreviousVersions { get; }
    public DeletionHistoryViewModel DeletionHistory { get; }
    public UnsavedWorkViewModel UnsavedWork { get; }
    public DefragViewModel Defrag { get; }
    public SurfaceScanViewModel SurfaceScan { get; }
    public ToolsViewModel Tools { get; }

    public ObservableCollection<PageViewModel> Pages { get; }

    public PageViewModel CurrentPage
    {
        get => _currentPage;
        set
        {
            if (value is null) return;
            var previous = _currentPage;
            if (!SetProperty(ref _currentPage, value)) return;
            previous.OnDeactivated();
            value.OnActivated();
        }
    }

    public bool IsAdmin { get; } = Admin.IsElevated;
    public string AdminText => IsAdmin ? "Running as administrator" : "Without administrator rights";
    public string VersionText => $"v{App.Version}";

    public ICommand RestartAsAdminCommand { get; }

    /// <summary>Opens the user guide at the topic for the current page (Help button, F1)</summary>
    public ICommand HelpCommand { get; }
    public ICommand InstallAppUpdateCommand { get; }
    public ICommand DismissAppUpdateCommand { get; }

    // ------------------------------------------------------------ Purgia update (Velopack)
    private string? _appUpdateVersion;
    private string _appUpdateText = "";
    private bool _updating;

    /// <summary>Available version; null = none</summary>
    public string? AppUpdateVersion
    {
        get => _appUpdateVersion;
        private set
        {
            if (!SetProperty(ref _appUpdateVersion, value)) return;
            OnPropertyChanged(nameof(HasAppUpdate));
            AppUpdateText = UpdateBannerText();
        }
    }

    private string UpdateBannerText() => AppUpdateVersion is not { } v ? ""
        : UpdateService.AvailableIsDowngrade
            ? $"Purgia {v} from the {UpdateService.Channel} channel is available (you have {App.Version}). Switching installs it."
            : $"A new Purgia version {v} is available (you have {App.Version}).";

    public bool HasAppUpdate => AppUpdateVersion is not null;
    public string AppUpdateText { get => _appUpdateText; private set => SetProperty(ref _appUpdateText, value); }

    /// <summary>Delayed startup check</summary>
    public async Task CheckAppUpdateAsync(bool force = false)
    {
        if (!force && !App.Settings.CheckForAppUpdates) return;
        if (!force) await Task.Delay(TimeSpan.FromSeconds(4));
        AppUpdateVersion = await UpdateService.CheckAsync();
    }

    private async Task InstallAppUpdateAsync()
    {
        if (Pages.Any(p => p.IsBusy) && !Dialogs.Confirm("An operation is in progress. The update will interrupt it and restart Purgia. Continue?"))
            return;
        _updating = true;
        try
        {
            await UpdateService.DownloadAndRestartAsync(p => Application.Current.Dispatcher.InvokeAsync(() =>
                AppUpdateText = $"Downloading Purgia {AppUpdateVersion}… {p} %"));
        }
        catch (Exception ex)
        {
            Dialogs.Error("Update failed: " + ex.Message);
            AppUpdateText = UpdateBannerText();
        }
        finally { _updating = false; }
    }
    public ICommand OpenSettingsCommand { get; }
    public ICommand WhatsNewCommand { get; }

    public void Navigate(PageViewModel page) => CurrentPage = page;

    /// <summary>--analyze from the context menu</summary>
    /// <summary>Opens File recovery filtered to a name from the deletion history</summary>
    private void OpenInRecovery(string drive, string name)
    {
        var match = Recovery.Drives.FirstOrDefault(d => d.StartsWith(drive, StringComparison.OrdinalIgnoreCase));
        if (match is not null) Recovery.Drive = match;
        Recovery.FilterText = name;
        Navigate(Recovery);
        if (Recovery.Rows.Count == 0 && Recovery.ScanCommand.CanExecute(null)) Recovery.ScanCommand.Execute(null);
    }

    /// <summary>"Erase securely with Purgia" from the Explorer context menu (also from other Purgia processes)</summary>
    public void EraseFromCommandLine(string path)
    {
        Navigate(SecureErase);
        SecureErase.AddPath(path);
    }

    /// <summary>"Uninstall with Purgia" from the Explorer context menu</summary>
    public void UninstallFromCommandLine(string path)
    {
        Navigate(Apps);
        _ = Apps.UninstallForPathAsync(path);
    }

    public void AnalyzeFromCommandLine(string path)
    {
        Analyzer.RootPath = path;
        Navigate(Analyzer);
        if (Analyzer.AnalyzeCommand.CanExecute(null)) Analyzer.AnalyzeCommand.Execute(null);
    }

    private void RestartAsAdmin()
    {
        if (Pages.Any(p => p.IsBusy) &&
            !Dialogs.Confirm("An operation is in progress. Restarting will interrupt it. Continue?"))
            return;

        if (Admin.RestartElevated())
            Application.Current.Shutdown();
    }

    private void OpenSettings()
    {
        var w = new SettingsWindow { Owner = Application.Current.MainWindow };
        if (w.ShowDialog() == true) LiveLog.ApplySettings();
    }
}
