using System.Windows;
using System.Windows.Media;

namespace Purgia.Wpf.Tour;

/// <summary>Marks an element the tour can highlight: tour:TourTarget.Id="advice"</summary>
public static class TourTarget
{
    public static readonly DependencyProperty IdProperty =
        DependencyProperty.RegisterAttached("Id", typeof(string), typeof(TourTarget), new PropertyMetadata(null));

    public static string? GetId(DependencyObject o) => (string?)o.GetValue(IdProperty);
    public static void SetId(DependencyObject o, string? value) => o.SetValue(IdProperty, value);

    /// <summary>Visible element with the id below <paramref name="root"/></summary>
    internal static FrameworkElement? Find(DependencyObject root, string id)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is FrameworkElement { IsVisible: true } fe && GetId(fe) == id) return fe;
            if (Find(child, id) is { } found) return found;
        }
        return null;
    }
}
