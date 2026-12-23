using System.Windows;
using System.Windows.Media;

namespace Purgia.Wpf.Controls;

/// <summary>Small line chart of values between 0 and 1 (the newest on the right), filled below the line</summary>
public sealed class SparklineControl : FrameworkElement
{
    public static readonly DependencyProperty ValuesProperty = DependencyProperty.Register(
        nameof(Values), typeof(IReadOnlyList<double>), typeof(SparklineControl),
        new FrameworkPropertyMetadata(Array.Empty<double>(), FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty CapacityProperty = DependencyProperty.Register(
        nameof(Capacity), typeof(int), typeof(SparklineControl),
        new FrameworkPropertyMetadata(120, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty ShowGridProperty = DependencyProperty.Register(
        nameof(ShowGrid), typeof(bool), typeof(SparklineControl), new FrameworkPropertyMetadata(true, FrameworkPropertyMetadataOptions.AffectsRender));

    public bool ShowGrid { get => (bool)GetValue(ShowGridProperty); set => SetValue(ShowGridProperty, value); }
    /// <summary>Not an array: XAML cannot bind one inside a template</summary>
    public IReadOnlyList<double> Values { get => (IReadOnlyList<double>)GetValue(ValuesProperty); set => SetValue(ValuesProperty, value); }

    /// <summary>Number of points across the full width</summary>
    public int Capacity { get => (int)GetValue(CapacityProperty); set => SetValue(CapacityProperty, value); }

    public SparklineControl()
    {
        Loaded += (_, _) => Services.ThemeManager.Changed += InvalidateVisual;
        Unloaded += (_, _) => Services.ThemeManager.Changed -= InvalidateVisual;
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        if (w <= 0 || h <= 0) return;

        var grid = new Pen(Services.ThemeManager.Brush("BorderBrush"), 1);
        foreach (var f in ShowGrid ? new[] { 0.25, 0.5, 0.75 } : [])
        {
            double y = Math.Round(h * f) + 0.5;
            dc.DrawLine(grid, new Point(0, y), new Point(w, y));
        }

        var values = Values;
        if (values is null || values.Count < 2) return;
        int cap = Math.Max(2, Capacity);
        double step = w / (cap - 1);
        double x0 = w - (values.Count - 1) * step;

        var line = new StreamGeometry();
        var area = new StreamGeometry();
        using (var l = line.Open())
        using (var a = area.Open())
        {
            for (int i = 0; i < values.Count; i++)
            {
                var p = new Point(x0 + i * step, h - Math.Clamp(values[i], 0, 1) * h);
                if (i == 0)
                {
                    l.BeginFigure(p, false, false);
                    a.BeginFigure(new Point(p.X, h), true, true);
                    a.LineTo(p, false, false);
                }
                else
                {
                    l.LineTo(p, true, true);
                    a.LineTo(p, false, false);
                }
            }
            a.LineTo(new Point(w, h), false, false);
        }
        line.Freeze();
        area.Freeze();

        var fill = Services.ThemeManager.Brush("AccentSoftBrush");
        dc.DrawGeometry(fill, null, area);
        dc.DrawGeometry(null, new Pen(Services.ThemeManager.Brush("AccentBrush"), 1.6) { LineJoin = PenLineJoin.Round }, line);
    }
}
