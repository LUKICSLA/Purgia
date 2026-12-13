using System.Windows;
using System.Windows.Media;
using Purgia.Core.DiskTest;

namespace Purgia.Wpf.Controls;

/// <summary>Surface test map: one cell per group of blocks, colored by the worst response time in it</summary>
public sealed class SurfaceMapControl : FrameworkElement
{
    private const double Cell = 9, Gap = 2;

    public static readonly DependencyProperty CellsProperty = DependencyProperty.Register(
        nameof(Cells), typeof(byte[]), typeof(SurfaceMapControl),
        new FrameworkPropertyMetadata(Array.Empty<byte>(), FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary><see cref="BlockClass"/> per cell</summary>
    public byte[] Cells { get => (byte[])GetValue(CellsProperty); set => SetValue(CellsProperty, value); }

    public SurfaceMapControl()
    {
        Loaded += (_, _) => Services.ThemeManager.Changed += InvalidateVisual;
        Unloaded += (_, _) => Services.ThemeManager.Changed -= InvalidateVisual;
    }

    // fast reads: teal shades like the defragmentation map; slow: amber → red; unreadable: near black / white
    private static readonly Brush[] Light =
    {
        Frozen(0xE1, 0xE7, 0xEB), Frozen(0xA7, 0xF0, 0xE3), Frozen(0x4F, 0xC9, 0xB8), Frozen(0x0B, 0x7A, 0x75),
        Frozen(0xEA, 0xB3, 0x08), Frozen(0xF9, 0x73, 0x16), Frozen(0xDC, 0x26, 0x26), Frozen(0x1F, 0x29, 0x37),
    };
    private static readonly Brush[] Dark =
    {
        Frozen(0x2A, 0x31, 0x3B), Frozen(0x1D, 0x4A, 0x46), Frozen(0x23, 0x86, 0x7C), Frozen(0x2E, 0xC4, 0xB3),
        Frozen(0xF5, 0xC5, 0x42), Frozen(0xFB, 0x92, 0x3C), Frozen(0xF0, 0x52, 0x52), Frozen(0xF3, 0xF4, 0xF6),
    };

    public static Brush BrushFor(int cls) => (Services.ThemeManager.IsDark ? Dark : Light)[Math.Clamp(cls, 0, 7)];

    private static Brush Frozen(byte r, byte g, byte b) { var x = new SolidColorBrush(Color.FromRgb(r, g, b)); x.Freeze(); return x; }

    private int Columns(double width) => Math.Max(1, (int)((width + Gap) / (Cell + Gap)));

    protected override Size MeasureOverride(Size available)
    {
        double width = double.IsInfinity(available.Width) ? 600 : available.Width;
        int count = Cells?.Length ?? 0;
        int cols = Columns(width);
        int rows = count == 0 ? 0 : (count + cols - 1) / cols;
        return new Size(width, rows == 0 ? 0 : rows * (Cell + Gap) - Gap);
    }

    protected override void OnRender(DrawingContext dc)
    {
        var cells = Cells;
        if (cells is null || cells.Length == 0) return;
        int cols = Columns(ActualWidth);
        var errorPen = new Pen(BrushFor((int)BlockClass.Over500ms), 1.4);
        errorPen.Freeze();
        for (int i = 0; i < cells.Length; i++)
        {
            var rect = new Rect(i % cols * (Cell + Gap), i / cols * (Cell + Gap), Cell, Cell);
            dc.DrawRectangle(BrushFor(cells[i]), null, rect);
            if (cells[i] == (byte)BlockClass.Error)
            {
                // a cross keeps unreadable cells recognizable without relying on color alone
                dc.DrawLine(errorPen, rect.TopLeft, rect.BottomRight);
                dc.DrawLine(errorPen, rect.TopRight, rect.BottomLeft);
            }
        }
    }
}

/// <summary>Legend square for one <see cref="BlockClass"/></summary>
public sealed class SurfaceSwatch : FrameworkElement
{
    public static readonly DependencyProperty ClassProperty = DependencyProperty.Register(
        nameof(Class), typeof(int), typeof(SurfaceSwatch), new FrameworkPropertyMetadata(0, FrameworkPropertyMetadataOptions.AffectsRender));

    public int Class { get => (int)GetValue(ClassProperty); set => SetValue(ClassProperty, value); }

    public SurfaceSwatch()
    {
        Width = 10;
        Height = 10;
        Loaded += (_, _) => Services.ThemeManager.Changed += InvalidateVisual;
        Unloaded += (_, _) => Services.ThemeManager.Changed -= InvalidateVisual;
    }

    protected override void OnRender(DrawingContext dc)
    {
        var rect = new Rect(0, 0, ActualWidth, ActualHeight);
        dc.DrawRectangle(SurfaceMapControl.BrushFor(Class), null, rect);
        if (Class == (int)BlockClass.Error)
        {
            var pen = new Pen(SurfaceMapControl.BrushFor((int)BlockClass.Over500ms), 1.2);
            dc.DrawLine(pen, rect.TopLeft, rect.BottomRight);
            dc.DrawLine(pen, rect.TopRight, rect.BottomLeft);
        }
    }
}
