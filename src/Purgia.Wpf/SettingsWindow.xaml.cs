using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Purgia.Core.SystemTools;
using Purgia.Wpf.Services;
using Purgia.Wpf.ViewModels;

namespace Purgia.Wpf;

public partial class SettingsWindow : Window
{
    private readonly SettingsViewModel _vm;
    private readonly Purgia.Core.Util.AppSettings _opened;

    public SettingsWindow()
    {
        InitializeComponent();
        App.ReloadSettings();
        _opened = Purgia.Core.Util.SettingsStore.Clone(App.Settings);
        _vm = new SettingsViewModel(_opened);
        DataContext = _vm;
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        // commit a TextBox being edited (the binding updates on lost focus)
        if (Keyboard.FocusedElement is TextBox tb)
            tb.GetBindingExpression(TextBox.TextProperty)?.UpdateSource();

        var old = _opened;
        var updated = _vm.ToSettings();
        var exe = Environment.ProcessPath ?? "";

        // scheduled task
        if (!AutoClean.SameTask(AutoCleanRules.From(updated), AutoCleanRules.From(old)))
        {
            try
            {
                AutoClean.Schedule(AutoCleanRules.From(updated), exe);
            }
            catch (Exception ex)
            {
                Dialogs.Error($"Automatic cleanup could not be configured: {ex.Message}");
                updated.AutoCleanSchedule = old.AutoCleanSchedule;
                updated.AutoCleanTime = old.AutoCleanTime;
                updated.AutoCleanDay = old.AutoCleanDay;
                updated.AutoCleanOnlyIdle = old.AutoCleanOnlyIdle;
                updated.AutoCleanOnBattery = old.AutoCleanOnBattery;
            }
        }

        // context menu
        if (updated.ExplorerContextMenu != old.ExplorerContextMenu)
        {
            try
            {
                if (updated.ExplorerContextMenu) ExplorerIntegration.Install(exe);
                else ExplorerIntegration.Uninstall();
            }
            catch (Exception ex)
            {
                Dialogs.Error($"The context menu could not be changed: {ex.Message}");
                updated.ExplorerContextMenu = old.ExplorerContextMenu;
            }
        }
        if (updated.ExplorerEraseMenu != old.ExplorerEraseMenu)
        {
            try
            {
                if (updated.ExplorerEraseMenu) EraseMenu.Install(exe);
                else EraseMenu.Uninstall();
            }
            catch (Exception ex)
            {
                Dialogs.Error($"The context menu could not be changed: {ex.Message}");
                updated.ExplorerEraseMenu = old.ExplorerEraseMenu;
            }
        }
        if (updated.ExplorerUninstallMenu != old.ExplorerUninstallMenu)
        {
            try
            {
                if (updated.ExplorerUninstallMenu) UninstallMenu.Install(exe);
                else UninstallMenu.Uninstall();
            }
            catch (Exception ex)
            {
                Dialogs.Error($"The context menu could not be changed: {ex.Message}");
                updated.ExplorerUninstallMenu = old.ExplorerUninstallMenu;
            }
        }

        bool rulesChanged = System.Text.Json.JsonSerializer.Serialize(updated.CustomRules) != System.Text.Json.JsonSerializer.Serialize(old.CustomRules);
        bool exclusionsChanged = !updated.Exclusions.SequenceEqual(old.Exclusions);
        App.ReplaceSettings(old, updated);
        if (updated.Theme != old.Theme) ThemeManager.Apply(ThemeManager.Parse(updated.Theme));
        if (rulesChanged || exclusionsChanged) App.RaiseCustomRulesChanged();

        // background monitoring
        if (updated.MonitorEnabled != old.MonitorEnabled)
        {
            try { App.ApplyMonitor(updated.MonitorEnabled); }
            catch (Exception ex) { Dialogs.Error($"Monitoring could not be changed: {ex.Message}"); }
        }

        // update channel: offer the other channel's version right away
        if (UpdateService.Normalize(updated.UpdateChannel) != UpdateService.Normalize(old.UpdateChannel)
            && UpdateService.IsInstalled && Owner?.DataContext is MainViewModel mainVm)
            _ = mainVm.CheckAppUpdateAsync(force: true);
        DialogResult = true;
    }

    private void OnMove(object sender, RoutedEventArgs e)
    {
        var main = Owner?.DataContext as MainViewModel;
        DialogResult = false;
        _ = main?.MoveToProgramFilesAsync();
    }
}
