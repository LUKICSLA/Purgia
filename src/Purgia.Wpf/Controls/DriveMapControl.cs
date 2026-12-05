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

    private static readonly Brush Free = Frozen(Color.FromRgb(0xE2, 0xE8, 0xF0));
    private static readonly Brush Fragmented = Frozen(Color.FromRgb(0xDC, 0x26, 0x26));
    private static readonly Brush[] UsedShades = Enumerable.Range(0, 5).Select(i =>
        Frozen(Lerp(Color.FromRgb(0x99, 0xF6, 0xE4), Color.FromRgb(0x0F, 0x76, 0x6E), i / 4.0))).ToArray();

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
        int cols = Columns(ActualWidth);
        for (int i = 0; i < cells.Length; i++)
        {
            double v = cells[i];
            if (v < 0) continue;
            Brush b = i < marked.Length && marked[i] ? Fragmented
                : v <= 0.001 ? Free
                : UsedShades[Math.Min(4, (int)(v * 4.999))];
            dc.DrawRectangle(b, null, new Rect(i % cols * (Cell + Gap), i / cols * (Cell + Gap), Cell, Cell));
        }
    }
}
