using System.Windows;
using System.Windows.Media;

namespace Purgia.Wpf.Controls;

/// <summary>Disk map; red = fragmented files</summary>
public sealed class DriveMapControl : FrameworkElement
{
    private const double Cell = 9, Gap = 2;

    public static readonly DependencyProperty CellsProperty = DependencyProperty.Register(
        nameof(Cells), typeof(double[]), typeof(DriveMapControl),
        new FrameworkPropertyMetadata(Array.Empty<double>(), FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty MarkedProperty = DependencyProperty.Register(
        nameof(Marked), typeof(bool[]), typeof(DriveMapControl),
        new FrameworkPropertyMetadata(Array.Empty<bool>(), FrameworkPropertyMetadataOptions.AffectsRender));

    public double[] Cells { get => (double[])GetValue(CellsProperty); set => SetValue(CellsProperty, value); }
    public bool[] Marked { get => (bool[])GetValue(MarkedProperty); set => SetValue(MarkedProperty, value); }

    // light: pale -> deep teal; dark: dim -> bright teal (fuller = stronger)
    private static readonly Brush[] UsedLight = Shades(Color.FromRgb(0xA7, 0xF0, 0xE3), Color.FromRgb(0x0B, 0x7A, 0x75));
    private static readonly Brush[] UsedDark = Shades(Color.FromRgb(0x1D, 0x4A, 0x46), Color.FromRgb(0x2E, 0xC4, 0xB3));

    public DriveMapControl()
    {
        Loaded += (_, _) => Services.ThemeManager.Changed += InvalidateVisual;
        Unloaded += (_, _) => Services.ThemeManager.Changed -= InvalidateVisual;
    }

    private static Brush[] Shades(Color from, Color to) => Enumerable.Range(0, 5).Select(i => Frozen(Lerp(from, to, i / 4.0))).ToArray();

    private static Brush Frozen(Color c) { var b = new SolidColorBrush(c); b.Freeze(); return b; }
    private static Color Lerp(Color a, Color b, double t) => Color.FromRgb(
        (byte)(a.R + (b.R - a.R) * t), (byte)(a.G + (b.G - a.G) * t), (byte)(a.B + (b.B - a.B) * t));

    private int Columns(double width) => Math.Max(1, (int)((width + Gap) / (Cell + Gap)));

    protected override Size MeasureOverride(Size available)
    {
        double width = double.IsInfinity(available.Width) ? 600 : available.Width;
        int count = Cells?.Length ?? 0;
        int rows = count == 0 ? 0 : (count + Columns(width) - 1) / Columns(width);
        return new Size(width, rows == 0 ? 0 : rows * (Cell + Gap) - Gap);
    }

    protected override void OnRender(DrawingContext dc)
    {
        var cells = Cells;
        if (cells is null || cells.Length == 0) return;
        var marked = Marked ?? Array.Empty<bool>();
        var free = Services.ThemeManager.Brush("MapFreeBrush");
        var fragmented = Services.ThemeManager.Brush("MapFragmentedBrush");
        var used = Services.ThemeManager.IsDark ? UsedDark : UsedLight;
        int cols = Columns(ActualWidth);
        for (int i = 0; i < cells.Length; i++)
        {
            double v = cells[i];
            if (v < 0) continue;
            Brush b = i < marked.Length && marked[i] ? fragmented
                : v <= 0.001 ? free
                : used[Math.Min(4, (int)(v * 4.999))];
            dc.DrawRectangle(b, null, new Rect(i % cols * (Cell + Gap), i / cols * (Cell + Gap), Cell, Cell));
        }
    }
}
