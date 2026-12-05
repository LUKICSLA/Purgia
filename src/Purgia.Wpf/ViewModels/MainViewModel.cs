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
        EmptyFolders = new EmptyFoldersViewModel();
        Projects = new ProjectsViewModel();
        Registry = new RegistryViewModel();
        Startup = new StartupViewModel();
        Apps = new AppsViewModel();
        Health = new HealthViewModel();
        Updates = new UpdatesViewModel();
        Recovery = new RecoveryViewModel();
        Defrag = new DefragViewModel();
        Tools = new ToolsViewModel();

        Pages = new ObservableCollection<PageViewModel>
        {
            Dashboard, Cleaner, Registry, Startup, Apps, Updates, Analyzer, LargeFiles, Duplicates, EmptyFolders, Projects, Recovery, Defrag, Health, Tools,
        };
        _currentPage = Dashboard;

        RestartAsAdminCommand = new RelayCommand(RestartAsAdmin, () => !IsAdmin);
        InstallAppUpdateCommand = new AsyncCommand(InstallAppUpdateAsync, () => !_updating);
        DismissAppUpdateCommand = new RelayCommand(() => AppUpdateVersion = null);
        OpenSettingsCommand = new RelayCommand(OpenSettings);
    }

    public LiveLogViewModel LiveLog { get; }
    public DashboardViewModel Dashboard { get; }
    public CleanerViewModel Cleaner { get; }
    public AnalyzerViewModel Analyzer { get; }
    public LargeFilesViewModel LargeFiles { get; }
    public DuplicatesViewModel Duplicates { get; }
    public EmptyFoldersViewModel EmptyFolders { get; }
    public ProjectsViewModel Projects { get; }
    public RegistryViewModel Registry { get; }
    public StartupViewModel Startup { get; }
    public AppsViewModel Apps { get; }
    public HealthViewModel Health { get; }
    public UpdatesViewModel Updates { get; }
    public RecoveryViewModel Recovery { get; }
    public DefragViewModel Defrag { get; }
    public ToolsViewModel Tools { get; }

    public ObservableCollection<PageViewModel> Pages { get; }

    public PageViewModel CurrentPage
    {
        get => _currentPage;
        set
        {
            if (value is null) return;
            if (SetProperty(ref _currentPage, value)) value.OnActivated();
        }
    }

    public bool IsAdmin { get; } = Admin.IsElevated;
    public string AdminText => IsAdmin ? "Running as administrator" : "Without administrator rights";
    public string VersionText => $"v{App.Version}";

    public ICommand RestartAsAdminCommand { get; }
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
            AppUpdateText = value is null ? "" : $"A new Purgia version {value} is available (you have {App.Version}).";
        }
    }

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
            AppUpdateText = $"A new Purgia version {AppUpdateVersion} is available (you have {App.Version}).";
        }
        finally { _updating = false; }
    }
    public ICommand OpenSettingsCommand { get; }

    public void Navigate(PageViewModel page) => CurrentPage = page;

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
        if (w.ShowDialog() == true) LiveLog.ApplySettings();
    }
}
