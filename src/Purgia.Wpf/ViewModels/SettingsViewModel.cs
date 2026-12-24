using System.Collections.ObjectModel;
using System.Windows.Input;
using Purgia.Core.Cleaning;
using Purgia.Core.IO;
using Purgia.Core.SystemTools;
using Purgia.Core.Util;
using Purgia.Wpf.Mvvm;
using Purgia.Wpf.Services;

namespace Purgia.Wpf.ViewModels;

/// <summary>Category of automatic cleanup</summary>
public sealed class AutoCategoryVm
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public bool IsChecked { get; set; }
}

/// <summary>Edits a copy; saved by Save</summary>
public sealed partial class SettingsViewModel : ObservableObject
{
    private readonly AppSettings _opened;
    private string? _selectedExclusion;

    public SettingsViewModel(AppSettings s)
    {
        _opened = s;
        SecureDeleteMethod = WipeMethods.Default;
        LoadChoices(s);
        var auto = AutoCleanRules.From(s);
        UpdateChannelIndex = UpdateService.Normalize(s.UpdateChannel) == UpdateService.Nightly ? 1 : 0;
        if (!AutoCleanTimes.Contains(AutoCleanTime)) AutoCleanTimes = AutoCleanTimes.Append(AutoCleanTime).Order(StringComparer.Ordinal).ToArray(); // edited by hand
        AutoCleanOwnCategories = s.AutoCleanOwnCategories;
        _autoCategories = s.AutoCleanCategories;
        // the first time it starts from what the Cleanup page has ticked
        var ticked = AutoClean.SelectCategories(s.AutoCleanCategories.Count > 0 ? s.AutoCleanCategories : s.CategorySelection, s.CustomRules).Select(c => c.Id).ToHashSet();
        AutoCategories = AutoClean.SafeCategories(s.CustomRules)
            .Select(c => new AutoCategoryVm { Id = c.Id, Name = $"{CleanCategory.GroupName(c.Group)} › {c.Name}", IsChecked = ticked.Contains(c.Id) }).ToList();
        PreviewAutoCleanCommand = new AsyncCommand(() => TryAutoCleanAsync(preview: true));
        RunAutoCleanCommand = new AsyncCommand(() => TryAutoCleanAsync(preview: false));
        RepairAutoCleanCommand = new AsyncCommand(RepairAutoCleanAsync);
        _savedAutoClean = auto;
        _ = CheckAutoCleanTaskAsync();
        LoadAutoCleanHistory();
        Exclusions = new ObservableCollection<string>(s.Exclusions);
        CustomRules = new ObservableCollection<CustomCleanRule>(s.CustomRules.Select(Clone));
        BrowseRuleFolderCommand = new RelayCommand(() => { if (Dialogs.PickFolder(NewRuleFolder, "Folder to clean") is { } p) NewRuleFolder = p; });
        AddRuleCommand = new RelayCommand(AddRule, () => !string.IsNullOrWhiteSpace(NewRuleFolder));
        RemoveRuleCommand = new RelayCommand(() => { if (SelectedRule is { } r) CustomRules.Remove(r); }, () => SelectedRule is not null);

        AddExclusionCommand = new RelayCommand(AddExclusion);
        RemoveExclusionCommand = new RelayCommand(() => { if (SelectedExclusion is { } e) Exclusions.Remove(e); }, () => SelectedExclusion is not null);
        OpenLogsCommand = new RelayCommand(() => Dialogs.OpenFolder(Log.LogDirectory));
        WhatsNewCommand = new RelayCommand(App.ShowReleaseNotes);
        ResetCommand = new RelayCommand(Reset);
    }

    public bool UseRecycleBinForTools { get; set; }
    public int TempMinAgeHours { get; set; }
    public bool ConfirmBeforeDelete { get; set; }
    public bool WriteLog { get; set; }
    public int KeepLogsDays { get; set; }
    public int AnalyzerGroupSmallFilesKb { get; set; }
    public bool EmptyFoldersIgnoreJunkFiles { get; set; }
    public int ScanThreads { get; set; }
    public bool ShowGuide { get; set; }
    public bool ShowLiveLog { get; set; }
    public bool ExplorerContextMenu { get; set; }
    public bool ExplorerUninstallMenu { get; set; }
    public bool ExplorerEraseMenu { get; set; }
    public bool SecureDeleteAll { get; set; }
    public WipeMethod SecureDeleteMethod { get; set; }
    public IReadOnlyList<WipeMethod> WipeMethodList => WipeMethods.All;
    public bool CheckForAppUpdates { get; set; }
    public bool AdvisorOnStart { get; set; }
    public bool AdvisorLearn { get; set; }
    private string _forgetAdvisorText = "";
    public string ForgetAdvisorText { get => _forgetAdvisorText; private set => SetProperty(ref _forgetAdvisorText, value); }
    public ICommand ForgetAdvisorCommand => _forgetAdvisor ??= new RelayCommand(() =>
    {
        Purgia.Core.Analysis.AdvisorStore.Forget();
        ForgetAdvisorText = "Forgotten.";
    });
    private ICommand? _forgetAdvisor;
    public int UpdateChannelIndex { get; set; }
    public string[] UpdateChannelOptions { get; } =
    {
        "Stable – tested releases (recommended)",
        "Nightly – automatic build of the latest changes, may contain bugs"
    };
    public string InstallText => UpdateService.IsInstalled
        ? $"Installed version {App.Version} ({UpdateService.Channel}{(AllUsersInstall.InProgramFiles ? ", Program Files" : "")}) · updates from {UpdateService.RepoUrl}/releases"
        : $"Development build {App.Version} (running outside an installation) – updates are not checked.";

    /// <summary>Installed by Setup.exe in the user's folder</summary>
    public bool CanMove => AllUsersInstall.CanMove;

    private string _updateCheckText = "";
    public string UpdateCheckText { get => _updateCheckText; private set => SetProperty(ref _updateCheckText, value); }
    public ICommand CheckUpdatesNowCommand => _checkNow ??= new AsyncCommand(async () =>
    {
        UpdateCheckText = "Checking…";
        if (!UpdateService.IsInstalled) { UpdateCheckText = "The check only works in the installed version."; return; }
        if (System.Windows.Application.Current.MainWindow?.DataContext is MainViewModel vm)
        {
            await vm.CheckAppUpdateAsync(force: true);
            UpdateCheckText = vm.HasAppUpdate
                ? $"Version {vm.AppUpdateVersion} is available – you will find it in the bar at the top of the main window."
                : UpdateService.CheckFailed ? "The check failed. Purgia could not reach GitHub, try it again later."
                : $"You have the latest {UpdateService.Channel} version.";
        }
    });
    private ICommand? _checkNow;
    public bool MonitorEnabled { get; set; }
    public int MonitorLowSpaceGb { get; set; }
    public int MonitorJunkGb { get; set; }
    public bool MonitorCleanBrowsersOnClose { get; set; }
    public bool MonitorAutoCleanLowSpace { get; set; }
    public bool MonitorKeepAppsAsleep { get; set; }
    public bool MonitorDisks { get; set; }

    // ------------------------------------------------------------------ custom cleanup rules
    private string _newRuleFolder = "";
    private string _newRuleMasks = "*.tmp;*.log";
    private CustomCleanRule? _selectedRule;
    public ObservableCollection<CustomCleanRule> CustomRules { get; }
    public CustomCleanRule? SelectedRule { get => _selectedRule; set => SetProperty(ref _selectedRule, value); }
    public string NewRuleFolder { get => _newRuleFolder; set { if (SetProperty(ref _newRuleFolder, value)) CommandManager.InvalidateRequerySuggested(); } }
    public string NewRuleMasks { get => _newRuleMasks; set => SetProperty(ref _newRuleMasks, value); }
    public string NewRuleName { get; set; } = "";
    public bool NewRuleSubfolders { get; set; } = true;
    public int NewRuleMinAgeDays { get; set; }
    public ICommand BrowseRuleFolderCommand { get; }
    public ICommand AddRuleCommand { get; }
    public ICommand RemoveRuleCommand { get; }

    private static CustomCleanRule Clone(CustomCleanRule r) => new()
    {
        Id = r.Id, Name = r.Name, Folder = r.Folder, Masks = r.Masks, IncludeSubfolders = r.IncludeSubfolders, MinAgeDays = r.MinAgeDays,
    };

    private void AddRule()
    {
        var rule = new CustomCleanRule
        {
            Name = NewRuleName.Trim(), Folder = NewRuleFolder.Trim(), Masks = NewRuleMasks.Trim(),
            IncludeSubfolders = NewRuleSubfolders, MinAgeDays = NewRuleMinAgeDays,
        };
        try { rule.Folder = PathSafety.Normalize(rule.Folder); } catch { }
        if (Purgia.Core.Cleaning.CustomRules.Validate(rule) is { } error) { Dialogs.Error(error); return; }
        if (CustomRules.Any(r => string.Equals(r.Folder, rule.Folder, StringComparison.OrdinalIgnoreCase) && r.Masks == rule.Masks))
        { Dialogs.Error("The same rule already exists."); return; }
        CustomRules.Add(rule);
        NewRuleFolder = "";
        NewRuleName = "";
        OnPropertyChanged(nameof(NewRuleName));
    }

    public string? SelectedExclusion { get => _selectedExclusion; set => SetProperty(ref _selectedExclusion, value); }

    public string AboutText => $"Purgia {App.Version} · © Lukáš “LUKI” Maár";
    public string SettingsPath => SettingsStore.FilePath;

    public ICommand AddExclusionCommand { get; }
    public ICommand RemoveExclusionCommand { get; }
    public ICommand OpenLogsCommand { get; }
    public ICommand WhatsNewCommand { get; }
    public ICommand ResetCommand { get; }

    private void AddExclusion()
    {
        if (Dialogs.PickFolder(null, "Folder that Purgia never deletes") is not { } p) return;
        p = PathSafety.Normalize(p);
        if (!Exclusions.Contains(p, StringComparer.OrdinalIgnoreCase)) Exclusions.Add(p);
    }

    private void Reset()
    {
        LoadChoices(new AppSettings());
        OnPropertyChanged(""); // all of them
    }

    /// <summary>Everything "Defaults" resets; not what belongs to this PC and its user: exclusions, own rules, chosen categories, update channel</summary>
    private void LoadChoices(AppSettings s)
    {
        UseRecycleBinForTools = s.UseRecycleBinForTools;
        TempMinAgeHours = s.TempMinAgeHours;
        ConfirmBeforeDelete = s.ConfirmBeforeDelete;
        WriteLog = s.WriteLog;
        KeepLogsDays = s.KeepLogsDays;
        AnalyzerGroupSmallFilesKb = s.AnalyzerGroupSmallFilesKb;
        EmptyFoldersIgnoreJunkFiles = s.EmptyFoldersIgnoreJunkFiles;
        ScanThreads = s.ScanThreads;
        FastDriveScan = s.FastDriveScan;
        SkipVirtualizedFolders = s.SkipVirtualizedFolders;
        ShowGuide = s.ShowGuide;
        ShowLiveLog = s.ShowLiveLog;
        LiveLogLines = s.LiveLogLines;
        ExplorerContextMenu = s.ExplorerContextMenu;
        ExplorerUninstallMenu = s.ExplorerUninstallMenu;
        ExplorerEraseMenu = s.ExplorerEraseMenu;
        SecureDeleteAll = s.SecureDeleteAll;
        SecureDeleteMethod = WipeMethods.Get(s.SecureDeleteWipe);
        CheckForAppUpdates = s.CheckForAppUpdates;
        AdvisorOnStart = s.AdvisorOnStart;
        AdvisorLearn = s.AdvisorLearn;
        MonitorEnabled = s.MonitorEnabled;
        MonitorLowSpaceGb = s.MonitorLowSpaceGb;
        MonitorJunkGb = s.MonitorJunkGb;
        MonitorCleanBrowsersOnClose = s.MonitorCleanBrowsersOnClose;
        MonitorAutoCleanLowSpace = s.MonitorAutoCleanLowSpace;
        MonitorKeepAppsAsleep = s.MonitorKeepAppsAsleep;
        MonitorDisks = s.MonitorDisks;
        ThemeIndex = s.Theme switch { "light" => 1, "dark" => 2, _ => 0 };
        var auto = AutoCleanRules.From(s);
        AutoCleanIndex = (int)auto.Schedule;
        AutoCleanTime = auto.Time;
        AutoCleanDayIndex = Array.IndexOf(WeekDays, auto.Day);
        AutoCleanOnlyIdle = s.AutoCleanOnlyIdle;
        AutoCleanOnBattery = s.AutoCleanOnBattery;
        AutoCleanBelowFreePercent = s.AutoCleanBelowFreePercent;
        AutoCleanUntilFreePercent = s.AutoCleanUntilFreePercent;
        AutoCleanMinCategoryMb = s.AutoCleanMinCategoryMb;
        AutoCleanSkipComingBack = s.AutoCleanSkipComingBack;
        AutoCleanSkipRunning = s.AutoCleanSkipRunning;
        AutoCleanNotify = s.AutoCleanNotify;
    }

    /// <summary>Keeps choices for categories that do not exist on this PC right now; empty until the user turns the own selection on</summary>
    private Dictionary<string, bool> OwnCategories()
    {
        var d = new Dictionary<string, bool>(_autoCategories);
        if (AutoCleanOwnCategories || d.Count > 0)
            foreach (var c in AutoCategories) d[c.Id] = c.IsChecked;
        return d;
    }

    public AppSettings ToSettings() => new()
    {
        UseRecycleBinForTools = UseRecycleBinForTools,
        TempMinAgeHours = Math.Clamp(TempMinAgeHours, 0, 24 * 365),
        ConfirmBeforeDelete = ConfirmBeforeDelete,
        WriteLog = WriteLog,
        KeepLogsDays = Math.Clamp(KeepLogsDays, 1, 3650),
        AnalyzerGroupSmallFilesKb = Math.Clamp(AnalyzerGroupSmallFilesKb, 0, 1024 * 1024),
        EmptyFoldersIgnoreJunkFiles = EmptyFoldersIgnoreJunkFiles,
        ScanThreads = Math.Clamp(ScanThreads, 1, 16),
        ShowGuide = ShowGuide,
        ShowLiveLog = ShowLiveLog,
        ExplorerContextMenu = ExplorerContextMenu,
        ExplorerUninstallMenu = ExplorerUninstallMenu,
        ExplorerEraseMenu = ExplorerEraseMenu,
        SecureDeleteAll = SecureDeleteAll,
        SecureDeleteWipe = SecureDeleteMethod.Id,
        EraseMethod = _opened.EraseMethod,
        CheckForAppUpdates = CheckForAppUpdates,
        AdvisorOnStart = AdvisorOnStart,
        AdvisorLearn = AdvisorLearn,
        UpdateChannel = UpdateChannelIndex == 1 ? UpdateService.Nightly : UpdateService.Stable,
        MonitorEnabled = MonitorEnabled,
        MonitorLowSpaceGb = Math.Clamp(MonitorLowSpaceGb, 1, 2000),
        MonitorJunkGb = Math.Clamp(MonitorJunkGb, 1, 500),
        MonitorCleanBrowsersOnClose = MonitorCleanBrowsersOnClose,
        MonitorAutoCleanLowSpace = MonitorAutoCleanLowSpace,
        MonitorKeepAppsAsleep = MonitorKeepAppsAsleep,
        MonitorDisks = MonitorDisks,
        Theme = ThemeIndex switch { 1 => "light", 2 => "dark", _ => "system" },
        AutoCleanSchedule = ((AutoCleanSchedule)Math.Max(0, AutoCleanIndex)).ToString(),
        AutoCleanTime = AutoCleanTime,
        AutoCleanDay = WeekDays[Math.Clamp(AutoCleanDayIndex, 0, 6)],
        AutoCleanOnlyIdle = AutoCleanOnlyIdle,
        AutoCleanOnBattery = AutoCleanOnBattery,
        AutoCleanBelowFreePercent = Math.Clamp(AutoCleanBelowFreePercent, 0, 90),
        AutoCleanUntilFreePercent = Math.Clamp(AutoCleanUntilFreePercent, 0, 90),
        AutoCleanMinCategoryMb = Math.Clamp(AutoCleanMinCategoryMb, 0, 100_000),
        AutoCleanSkipComingBack = AutoCleanSkipComingBack,
        AutoCleanSkipRunning = AutoCleanSkipRunning,
        AutoCleanNotify = AutoCleanNotify,
        AutoCleanOwnCategories = AutoCleanOwnCategories,
        AutoCleanCategories = OwnCategories(),
        MenuFavorites = _opened.MenuFavorites.ToList(),
        MenuOpenGroups = _opened.MenuOpenGroups?.ToList(),
        StatsBytesFreed = _opened.StatsBytesFreed,
        StatsFilesDeleted = _opened.StatsFilesDeleted,
        StatsRuns = _opened.StatsRuns,
        StatsLastRunUtc = _opened.StatsLastRunUtc,
        LastAutoCleanText = _opened.LastAutoCleanText,
        LastDefragText = _opened.LastDefragText,
        MoveOffered = _opened.MoveOffered,
        MovedFolders = _opened.MovedFolders.ToList(),
        SleepingApps = _opened.SleepingApps.ToList(),
        FreeSpaceHistory = _opened.FreeSpaceHistory.ToList(),
        LiveLogLines = Math.Clamp(LiveLogLines, 3, 15),
        FastDriveScan = FastDriveScan,
        SkipVirtualizedFolders = SkipVirtualizedFolders,
        Exclusions = Exclusions.ToList(),
        CustomRules = CustomRules.Select(Clone).ToList(),
        CategorySelection = new Dictionary<string, bool>(_opened.CategorySelection),
    };
}
