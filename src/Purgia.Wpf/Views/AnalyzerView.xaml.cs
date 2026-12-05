using System.Windows;
using System.Windows.Controls;
using Purgia.Wpf.ViewModels;

namespace Purgia.Wpf.Views;

public partial class AnalyzerView : UserControl
{
    public AnalyzerView() => InitializeComponent();

    private void Tree_SelectedItemChanged(object sender, RoutedPropertyChangedEventArgs<object> e)
    {
        if (DataContext is AnalyzerViewModel vm && e.NewValue is DirNodeVm node)
            vm.Selected = node;
    }
}
