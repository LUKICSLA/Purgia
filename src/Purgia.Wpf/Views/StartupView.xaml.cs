using System.Windows.Controls;

namespace Purgia.Wpf.Views;

public partial class StartupView : UserControl
{
    public StartupView() => InitializeComponent();

    /// <summary>Loads the boot log on first tab open</summary>
    private void OnTabChanged(object sender, SelectionChangedEventArgs e)
    {
        if (e.OriginalSource is TabControl { SelectedItem: TabItem { Name: "BootTab" } } && DataContext is ViewModels.StartupViewModel vm)
            vm.EnsureBootLoaded();
    }
}
