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
        FreeSpace = new FreeSpaceViewModel(this);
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
        Activity = new ActivityViewModel();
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
            Dashboard, Cleaner, FreeSpace, Registry, Activity, Startup, Performance, Memory, Apps, Updates, Drivers, Analyzer, LargeFiles, Duplicates, DownloadsTidy, Compression, InstallerCache, CloudFiles, FolderMover, PhotoPrivacy, EmptyFolders, Projects, Recovery, PreviousVersions, DeletionHistory, UnsavedWork, Defrag, SecureErase, Health, SurfaceScan, Tools,
        };
        _currentPage = Dashboard;

        // the tour and the menu use the same groups and descriptions
        Dashboard.Purpose = "State of this PC and what is worth doing now";
        var groups = Tour.TourContent.Build(this).Where(s => s.Pages.Length > 0).ToList();
        foreach (var p in groups.SelectMany(g => g.Pages)) p.Page.Purpose = p.Purpose;
        Menu = new MenuViewModel(Dashboard, groups.Select(g => (g.Title, (IReadOnlyList<PageViewModel>)g.Pages.Select(p => p.Page).ToList())),
            App.Settings.MenuFavorites, App.Settings.MenuOpenGroups, p => CurrentPage = p,
            (pinned, open) =>
            {
                App.Settings.MenuFavorites = pinned.ToList();
                App.Settings.MenuOpenGroups = open.ToList();
                App.SaveSettings();
            },
            action => Application.Current.Dispatcher.BeginInvoke(action));

        RestartAsAdminCommand = new RelayCommand(RestartAsAdmin, () => !IsAdmin);
        InstallAppUpdateCommand = new AsyncCommand(InstallAppUpdateAsync, () => !_updating);
        DismissAppUpdateCommand = new RelayCommand(DismissBanner);
        OpenSettingsCommand = new RelayCommand(OpenSettings);
        WhatsNewCommand = new RelayCommand(App.ShowReleaseNotes);
        TourCommand = new RelayCommand(() => { GuideOpen = false; (Application.Current.MainWindow as MainWindow)?.StartTour(); });
        HelpCommand = new RelayCommand(() => { GuideOpen = false; Help.HelpWindow.Open(Application.Current.MainWindow, CurrentPage.HelpId); });
    }

    public LiveLogViewModel LiveLog { get; }
    public DashboardViewModel Dashboard { get; }
    public CleanerViewModel Cleaner { get; }
    public FreeSpaceViewModel FreeSpace { get; }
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
    public ActivityViewModel Activity { get; }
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
    public MenuViewModel Menu { get; }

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
            Menu.SetCurrent(value);
            GuideOpen = false;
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
            RefreshBanner();
        }
    }

    private void RefreshBanner()
    {
        OnPropertyChanged(nameof(HasAppUpdate));
        OnPropertyChanged(nameof(HasBanner));
        OnPropertyChanged(nameof(BannerButton));
        AppUpdateText = UpdateBannerText();
    }

    private string UpdateBannerText() => AppUpdateVersion is not { } v
        ? OffersMove ? "Move Purgia to Program Files, where other programs cannot change it? Settings and history stay. Windows asks for permission now and before every later update." : ""
        : UpdateService.AvailableIsDowngrade
            ? $"Purgia {v} from the {UpdateService.Channel} channel is available (you have {App.Version}). Switching installs it."
            : $"A new Purgia version {v} is available (you have {App.Version}).";

    public bool HasAppUpdate => AppUpdateVersion is not null;

    /// <summary>Move to Program Files offered once in the same bar; later it is in Settings. An update comes first</summary>
    private bool OffersMove { get; set; }
    public bool HasBanner => HasAppUpdate || OffersMove;
    public string BannerButton => HasAppUpdate ? "Update and restart" : "Move and restart";

    private void DismissBanner()
    {
        if (HasAppUpdate) AppUpdateVersion = null;
        else if (OffersMove)
        {
            OffersMove = false;
            App.Settings.MoveOffered = true;
            App.SaveSettings();
            RefreshBanner();
        }
    }

    /// <summary>Installs Purgia into Program Files and starts it there</summary>
    public async Task MoveToProgramFilesAsync()
    {
        if (_updating) return;
        if (Pages.Any(p => p.IsBusy) && !Dialogs.Confirm("An operation is in progress. The move will interrupt it and restart Purgia. Continue?"))
            return;
        _updating = true;
        OffersMove = true;
        RefreshBanner();
        AppUpdateText = "Installing Purgia into Program Files… It restarts by itself, this can take a few minutes.";
        try
        {
            if (await AllUsersInstall.MoveAsync()) { Application.Current.Shutdown(); return; }
        }
        catch (Exception ex) { Dialogs.Error("The move failed: " + ex.Message); }
        finally { _updating = false; }
        AppUpdateText = UpdateBannerText();
    }
    public string AppUpdateText { get => _appUpdateText; private set => SetProperty(ref _appUpdateText, value); }

    /// <summary>Delayed startup check</summary>
    public async Task CheckAppUpdateAsync(bool force = false)
    {
        if (!force) await Task.Delay(TimeSpan.FromSeconds(4));
        if (force || App.Settings.CheckForAppUpdates) AppUpdateVersion = await UpdateService.CheckAsync();
        if (HasAppUpdate || OffersMove || App.Settings.MoveOffered || !AllUsersInstall.CanMove) return;
        OffersMove = true;
        RefreshBanner();
    }

    private async Task InstallAppUpdateAsync()
    {
        if (!HasAppUpdate) { await MoveToProgramFilesAsync(); return; }
        if (Pages.Any(p => p.IsBusy) && !Dialogs.Confirm("An operation is in progress. The update will interrupt it and restart Purgia. Continue?"))
            return;
        _updating = true;
        try
        {
            if (AllUsersInstall.InProgramFiles) AppUpdateText = $"Installing Purgia {AppUpdateVersion}… It restarts by itself.";
            bool done = await UpdateService.DownloadAndRestartAsync(p => Application.Current.Dispatcher.InvokeAsync(() =>
                AppUpdateText = $"Downloading Purgia {AppUpdateVersion}… {p} %"));
            if (!done) AppUpdateText = UpdateBannerText(); // declined in UAC
        }
        catch (Exception ex)
        {
            Dialogs.Error("Update failed: " + ex.Message);
            AppUpdateText = UpdateBannerText();
        }
        finally { _updating = false; }
    }
    public ICommand TourCommand { get; }

    // ------------------------------------------------------------ Purgi, the guide
    private bool _guideOpen;
    /// <summary>Settings › Guide</summary>
    public bool ShowGuide => App.Settings.ShowGuide;
    /// <summary>Purgi explains the current page</summary>
    public bool GuideOpen
    {
        get => _guideOpen;
        set
        {
            if (value) OnPropertyChanged(nameof(Guide));
            SetProperty(ref _guideOpen, value);
        }
    }
    public Help.PageGuide Guide => Help.PageGuide.For(CurrentPage);

    public ICommand OpenSettingsCommand { get; }
    public ICommand WhatsNewCommand { get; }

    public void Navigate(PageViewModel page) => CurrentPage = page;

    /// <summary>"Free up space" page for one drive (null = keep the chosen one)</summary>
    public void OpenFreeSpace(string? drive)
    {
        FreeSpace.SelectDrive(drive);
        Navigate(FreeSpace);
    }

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

    /// <summary>--analyze from the context menu</summary>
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
        if (w.ShowDialog() != true) return;
        LiveLog.ApplySettings();
        OnPropertyChanged(nameof(ShowGuide));
        Dashboard.GuideChanged();
        Dashboard.ShowAutoClean();
    }
}
