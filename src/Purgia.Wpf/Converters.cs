using System.Globalization;
using System.Windows;
using System.Windows.Data;
using Purgia.Core.Util;

namespace Purgia.Wpf;

public sealed class InverseBoolToVisibilityConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is true ? Visibility.Collapsed : Visibility.Visible;
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is Visibility v && v != Visibility.Visible;
}

public sealed class InverseBoolConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) => value is not true;
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => value is not true;
}

public sealed class BytesConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value switch
        {
            long l => ByteSize.Format(l),
            int i => ByteSize.Format(i),
            double d => ByteSize.Format((long)d),
            _ => "",
        };
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        Binding.DoNothing;
}

public sealed class NullOrEmptyToCollapsedConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is null || (value is string s && string.IsNullOrWhiteSpace(s)) || value is false
            ? Visibility.Collapsed
            : Visibility.Visible;
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        Binding.DoNothing;
}

/// <summary>Rows of the menu: pages and group titles</summary>
public sealed class MenuRowTemplate : System.Windows.Controls.DataTemplateSelector
{
    public DataTemplate? Page { get; set; }
    public DataTemplate? Group { get; set; }
    public override DataTemplate? SelectTemplate(object item, DependencyObject container) => item is ViewModels.MenuGroupVm ? Group : Page;
}

/// <summary>A group title can't be selected</summary>
public sealed class MenuRowStyle : System.Windows.Controls.StyleSelector
{
    public Style? Page { get; set; }
    public Style? Group { get; set; }
    public override Style? SelectStyle(object item, DependencyObject container) => item is ViewModels.MenuGroupVm ? Group : Page;
}

/// <summary>DateTime (UTC) -> local date and time</summary>
public sealed class DateConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is DateTime d && d > DateTime.MinValue.AddDays(1)
            ? (d.Kind == DateTimeKind.Utc ? d.ToLocalTime() : d).ToString("d MMM yyyy HH:mm", culture)
            : "";
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        Binding.DoNothing;
}

/// <summary>File path -> small thumbnail (images only)</summary>
public sealed class ThumbnailConverter : IValueConverter
{
    public object? Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is string p ? Services.ImageHasher.Thumbnail(p, 96) : null;
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => Binding.DoNothing;
}
