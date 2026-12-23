using System.Collections.ObjectModel;
using System.Windows.Input;
using Purgia.Core.Cleaning;
using Purgia.Core.IO;
using Purgia.Core.Util;
using Purgia.Wpf.Mvvm;
using Purgia.Wpf.Services;

namespace Purgia.Wpf.ViewModels;

/// <summary>Edits a copy; saved by Save</summary>
public sealed class SettingsViewModel : ObservableObject
{
    private string? _selectedExclusion;

    public SettingsViewModel(AppSettings s)
    {
        UseRecycleBinForTools = s.UseRecycleBinForTools;
        TempMinAgeHours = s.TempMinAgeHours;
        ConfirmBeforeDelete = s.ConfirmBeforeDelete;
        WriteLog = s.WriteLog;
        KeepLogsDays = s.KeepLogsDays;
        AnalyzerGroupSmallFilesKb = s.AnalyzerGroupSmallFilesKb;
        EmptyFoldersIgnoreJunkFiles = s.EmptyFoldersIgnoreJunkFiles;
        ScanThreads = s.ScanThreads;
        SkipVirtualizedFolders = s.SkipVirtualizedFolders;
        ShowLiveLog = s.ShowLiveLog;
        LiveLogLines = s.LiveLogLines;
        ExplorerContextMenu = s.ExplorerContextMenu;
        ExplorerUninstallMenu = s.ExplorerUninstallMenu;
        ExplorerEraseMenu = s.ExplorerEraseMenu;
        SecureDeleteAll = s.SecureDeleteAll;
        SecureDeleteMethod = Purgia.Core.IO.WipeMethods.Get(s.SecureDeleteWipe);
        CheckForAppUpdates = s.CheckForAppUpdates;
        AdvisorOnStart = s.AdvisorOnStart;
        AdvisorLearn = s.AdvisorLearn;
        UpdateChannelIndex = UpdateService.Normalize(s.UpdateChannel) == UpdateService.Nightly ? 1 : 0;
        MonitorEnabled = s.MonitorEnabled;
        MonitorLowSpaceGb = s.MonitorLowSpaceGb;
        MonitorJunkGb = s.MonitorJunkGb;
        MonitorCleanBrowsersOnClose = s.MonitorCleanBrowsersOnClose;
        MonitorAutoCleanLowSpace = s.MonitorAutoCleanLowSpace;
        MonitorKeepAppsAsleep = s.MonitorKeepAppsAsleep;
        ThemeIndex = s.Theme switch { "light" => 1, "dark" => 2, _ => 0 };
        AutoCleanIndex = s.AutoCleanSchedule switch { "Daily" => 1, "Weekly" => 2, _ => 0 };
        LastAutoCleanText = string.IsNullOrEmpty(s.LastAutoCleanText) ? "Has not run yet." : s.LastAutoCleanText;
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
    public bool ShowLiveLog { get; set; }
    public bool ExplorerContextMenu { get; set; }
    public bool ExplorerUninstallMenu { get; set; }
    public bool ExplorerEraseMenu { get; set; }
    public bool SecureDeleteAll { get; set; }
    public Purgia.Core.IO.WipeMethod SecureDeleteMethod { get; set; }
    public IReadOnlyList<Purgia.Core.IO.WipeMethod> WipeMethodList => Purgia.Core.IO.WipeMethods.All;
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
        ? $"Installed version {App.Version} ({UpdateService.Channel}) · updates from {UpdateService.RepoUrl}/releases"
        : $"Development build {App.Version} (running outside an installation) – updates are not checked.";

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
    public int AutoCleanIndex { get; set; }
    public int ThemeIndex { get; set; }
    public string[] ThemeOptions { get; } = { "Like Windows", "Light", "Dark" };
    public string[] AutoCleanOptions { get; } = { "Off", "Daily (12:00)", "Weekly (Sunday 12:00)" };
    public string LastAutoCleanText { get; }
    public string AutoCleanCategoriesText => "Will be cleaned: " + string.Join(", ",
        Purgia.Core.SystemTools.AutoClean.SelectCategories(App.Settings.CategorySelection, App.Settings.CustomRules).Select(c => c.Name.Replace(" – cache", "")).Take(12)) + " …";
    public int LiveLogLines { get; set; }
    public bool SkipVirtualizedFolders { get; set; }
    public string VirtualizedFoldersText => string.Join("\n", Purgia.Core.IO.ScanTuning.DefaultVirtualizedDirectories());
    public ObservableCollection<string> Exclusions { get; }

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
        var d = new AppSettings();
        UseRecycleBinForTools = d.UseRecycleBinForTools;
        TempMinAgeHours = d.TempMinAgeHours;
        ConfirmBeforeDelete = d.ConfirmBeforeDelete;
        WriteLog = d.WriteLog;
        KeepLogsDays = d.KeepLogsDays;
        AnalyzerGroupSmallFilesKb = d.AnalyzerGroupSmallFilesKb;
        EmptyFoldersIgnoreJunkFiles = d.EmptyFoldersIgnoreJunkFiles;
        ScanThreads = d.ScanThreads;
        SkipVirtualizedFolders = d.SkipVirtualizedFolders;
        ShowLiveLog = d.ShowLiveLog;
        LiveLogLines = d.LiveLogLines;
        foreach (var n in new[] { nameof(ShowLiveLog), nameof(LiveLogLines), nameof(ScanThreads), nameof(SkipVirtualizedFolders), nameof(UseRecycleBinForTools), nameof(TempMinAgeHours), nameof(ConfirmBeforeDelete), nameof(WriteLog),
                     nameof(KeepLogsDays), nameof(AnalyzerGroupSmallFilesKb), nameof(EmptyFoldersIgnoreJunkFiles) })
            OnPropertyChanged(n);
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
        ShowLiveLog = ShowLiveLog,
        ExplorerContextMenu = ExplorerContextMenu,
        ExplorerUninstallMenu = ExplorerUninstallMenu,
        ExplorerEraseMenu = ExplorerEraseMenu,
        SecureDeleteAll = SecureDeleteAll,
        SecureDeleteWipe = SecureDeleteMethod.Id,
        EraseMethod = App.Settings.EraseMethod,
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
        Theme = ThemeIndex switch { 1 => "light", 2 => "dark", _ => "system" },
        AutoCleanSchedule = AutoCleanIndex switch { 1 => "Daily", 2 => "Weekly", _ => "Off" },
        StatsBytesFreed = App.Settings.StatsBytesFreed,
        StatsFilesDeleted = App.Settings.StatsFilesDeleted,
        StatsRuns = App.Settings.StatsRuns,
        StatsLastRunUtc = App.Settings.StatsLastRunUtc,
        LastAutoCleanText = App.Settings.LastAutoCleanText,
        LastDefragText = App.Settings.LastDefragText,
        MovedFolders = App.Settings.MovedFolders.ToList(),
        SleepingApps = App.Settings.SleepingApps.ToList(),
        FreeSpaceHistory = App.Settings.FreeSpaceHistory.ToList(),
        LiveLogLines = Math.Clamp(LiveLogLines, 3, 15),
        SkipVirtualizedFolders = SkipVirtualizedFolders,
        Exclusions = Exclusions.ToList(),
        CustomRules = CustomRules.Select(Clone).ToList(),
        CategorySelection = new Dictionary<string, bool>(App.Settings.CategorySelection),
    };
}
