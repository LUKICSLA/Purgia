using System.Collections;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Purgia.Wpf.ViewModels;

namespace Purgia.Wpf;

/// <summary>DataGrid: double-click -> command, Space -> toggle check</summary>
public static class Behaviors
{
    // ------------------------------------------------------------ DoubleClickCommand
    public static readonly DependencyProperty DoubleClickCommandProperty = DependencyProperty.RegisterAttached(
        "DoubleClickCommand", typeof(ICommand), typeof(Behaviors), new PropertyMetadata(null, OnDoubleClickChanged));

    public static ICommand? GetDoubleClickCommand(DependencyObject d) => (ICommand?)d.GetValue(DoubleClickCommandProperty);
    public static void SetDoubleClickCommand(DependencyObject d, ICommand? value) => d.SetValue(DoubleClickCommandProperty, value);

    private static void OnDoubleClickChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not DataGrid grid) return;
        grid.MouseDoubleClick -= GridOnMouseDoubleClick;
        if (e.NewValue is not null) grid.MouseDoubleClick += GridOnMouseDoubleClick;
    }

    private static void GridOnMouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (sender is not DataGrid grid) return;
        // ignore double-click on a column header
        if (e.OriginalSource is DependencyObject src && FindParent<DataGridRow>(src) is null) return;
        var cmd = GetDoubleClickCommand(grid);
        var item = grid.SelectedItem;
        if (item is not null && cmd?.CanExecute(item) == true) cmd.Execute(item);
    }

    // ------------------------------------------------------------ SpaceTogglesCheck
    public static readonly DependencyProperty SpaceTogglesCheckProperty = DependencyProperty.RegisterAttached(
        "SpaceTogglesCheck", typeof(bool), typeof(Behaviors), new PropertyMetadata(false, OnSpaceChanged));

    public static bool GetSpaceTogglesCheck(DependencyObject d) => (bool)d.GetValue(SpaceTogglesCheckProperty);
    public static void SetSpaceTogglesCheck(DependencyObject d, bool value) => d.SetValue(SpaceTogglesCheckProperty, value);

    private static void OnSpaceChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not DataGrid grid) return;
        grid.PreviewKeyDown -= GridOnPreviewKeyDown;
        if (e.NewValue is true) grid.PreviewKeyDown += GridOnPreviewKeyDown;
    }

    private static void GridOnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Space || sender is not DataGrid grid) return;
        var rows = ((IList)grid.SelectedItems).OfType<CheckRowVm>().ToList();
        if (rows.Count == 0) return;
        bool target = !rows.All(r => r.IsChecked);
        // only the last change reports back: every report adds up the whole list again
        var changed = rows.Where(r => r.IsChecked != target).ToList();
        foreach (var r in changed.SkipLast(1)) r.SetCheckedSilently(target);
        changed[^1].IsChecked = target;
        e.Handled = true;
    }

    // ------------------------------------------------------------ AutoScrollToEnd (TextBox)
    public static readonly DependencyProperty AutoScrollToEndProperty = DependencyProperty.RegisterAttached(
        "AutoScrollToEnd", typeof(bool), typeof(Behaviors), new PropertyMetadata(false, OnAutoScrollChanged));

    public static bool GetAutoScrollToEnd(DependencyObject d) => (bool)d.GetValue(AutoScrollToEndProperty);
    public static void SetAutoScrollToEnd(DependencyObject d, bool value) => d.SetValue(AutoScrollToEndProperty, value);

    private static void OnAutoScrollChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not TextBox tb) return;
        tb.TextChanged -= TbOnTextChanged;
        if (e.NewValue is true) tb.TextChanged += TbOnTextChanged;
    }

    private static void TbOnTextChanged(object sender, TextChangedEventArgs e) => ((TextBox)sender).ScrollToEnd();

    private static T? FindParent<T>(DependencyObject child) where T : DependencyObject
    {
        var current = child;
        while (current is not null)
        {
            if (current is T t) return t;
            current = current is System.Windows.Media.Visual or System.Windows.Media.Media3D.Visual3D
                ? System.Windows.Media.VisualTreeHelper.GetParent(current)
                : LogicalTreeHelper.GetParent(current);
        }
        return null;
    }
}
