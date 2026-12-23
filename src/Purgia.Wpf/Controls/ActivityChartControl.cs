using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Purgia.Core.Util;

namespace Purgia.Wpf.Controls;

/// <param name="Label">Below the column</param>
/// <param name="Tip">Shown when the mouse is over it</param>
public sealed record ChartColumn(string Label, long Value, string Tip);

/// <summary>Column chart of one number over time with a grid; pointing at a column shows its value</summary>
public sealed class ActivityChartControl : FrameworkElement
{
    public static readonly DependencyProperty ColumnsProperty = DependencyProperty.Register(
        nameof(Columns), typeof(IReadOnlyList<ChartColumn>), typeof(ActivityChartControl),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender, (d, _) => ((ActivityChartControl)d).Point(-1)));

    public static readonly DependencyProperty IsBytesProperty = DependencyProperty.Register(
        nameof(IsBytes), typeof(bool), typeof(ActivityChartControl), new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender));

    public IReadOnlyList<ChartColumn>? Columns { get => (IReadOnlyList<ChartColumn>?)GetValue(ColumnsProperty); set => SetValue(ColumnsProperty, value); }
    /// <summary>The values are sizes</summary>
    public bool IsBytes { get => (bool)GetValue(IsBytesProperty); set => SetValue(IsBytesProperty, value); }

    private const double Bottom = 24, Top = 8;
    private readonly ToolTip _tip = new() { Placement = System.Windows.Controls.Primitives.PlacementMode.Relative };
    private int _hover = -1;
    private double _left;

    public ActivityChartControl()
    {
        _tip.PlacementTarget = this;
        Loaded += (_, _) => Services.ThemeManager.Changed += InvalidateVisual;
        Unloaded += (_, _) => { Services.ThemeManager.Changed -= InvalidateVisual; Point(-1); };
    }

    private double Slot => Columns is { Count: > 0 } c ? Math.Max(0, ActualWidth - _left) / c.Count : 0;

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        double x = e.GetPosition(this).X - _left;
        Point(Slot > 0 && x >= 0 ? Math.Min((int)(x / Slot), Columns!.Count - 1) : -1);
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        Point(-1);
    }

    private void Point(int column)
    {
        if (column == _hover) return;
        _hover = column;
        InvalidateVisual();
        if (column < 0 || Columns is not { } c) { _tip.IsOpen = false; return; }
        _tip.Content = c[column].Tip;
        _tip.HorizontalOffset = _left + Slot * column + Slot / 2 + 10;
        _tip.VerticalOffset = 4;
        _tip.IsOpen = true;
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight - Bottom;
        if (w <= 0 || h <= Top) return;
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, w, ActualHeight)); // the mouse is seen everywhere
        if (Columns is not { Count: > 0 } columns) return;

        var muted = Services.ThemeManager.Brush("MutedBrush");
        var grid = new Pen(Services.ThemeManager.Brush("BorderBrush"), 1);
        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        FormattedText Text(string s) => new(s, System.Globalization.CultureInfo.CurrentCulture, FlowDirection.LeftToRight, new Typeface("Segoe UI"), 11, muted, dpi);

        long max = Math.Max(1, columns.Max(c => c.Value)), step = ActivityChart.Step(max, IsBytes);
        long top = (max + step - 1) / step * step;
        var marks = new List<(long Value, FormattedText Text)>();
        for (long v = 0; v <= top; v += step) marks.Add((v, Text(IsBytes ? v == 0 ? "0" : ByteSize.Format(v) : v.ToString("N0"))));
        _left = Math.Ceiling(marks.Max(m => m.Text.Width)) + 12;
        double Y(long v) => Top + (h - Top) * (1 - (double)v / top);

        foreach (var (v, text) in marks)
        {
            double y = Math.Round(Y(v)) + 0.5;
            dc.DrawLine(grid, new Point(_left, y), new Point(w, y));
            dc.DrawText(text, new Point(_left - 8 - text.Width, y - text.Height / 2));
        }

        var fill = Services.ThemeManager.Brush("MapUsedBrush");
        var hover = Services.ThemeManager.Brush("AccentBrush");
        double slot = Slot, gap = Math.Max(2, slot * 0.25), width = Math.Min(48, Math.Max(1, slot - gap));
        if (_hover >= 0) dc.DrawRectangle(Services.ThemeManager.Brush("RowHoverBrush"), null, new Rect(_left + slot * _hover, Top, slot, h - Top));

        // labels: as many as fit, always with the newest
        double widest = columns.Max(c => Text(c.Label).Width) + 14;
        int every = Math.Max(1, (int)Math.Ceiling(widest / slot));
        for (int i = 0; i < columns.Count; i++)
        {
            double middle = _left + slot * i + slot / 2;
            if (columns[i].Value > 0)
            {
                double y = Math.Min(Y(columns[i].Value), h - 2), r = Math.Min(3, width / 2); // even a small number is visible
                var bar = new Rect(middle - width / 2, y, width, h - y);
                var g = new StreamGeometry();
                using (var c = g.Open())
                {
                    r = Math.Min(r, bar.Height);
                    c.BeginFigure(bar.BottomLeft, true, true);
                    c.LineTo(new Point(bar.Left, bar.Top + r), false, false);
                    c.ArcTo(new Point(bar.Left + r, bar.Top), new Size(r, r), 0, false, SweepDirection.Clockwise, false, false);
                    c.LineTo(new Point(bar.Right - r, bar.Top), false, false);
                    c.ArcTo(new Point(bar.Right, bar.Top + r), new Size(r, r), 0, false, SweepDirection.Clockwise, false, false);
                    c.LineTo(bar.BottomRight, false, false);
                }
                g.Freeze();
                dc.DrawGeometry(i == _hover ? hover : fill, null, g);
            }
            if ((columns.Count - 1 - i) % every != 0) continue;
            var label = Text(columns[i].Label);
            dc.DrawText(label, new Point(Math.Clamp(middle - label.Width / 2, _left, Math.Max(_left, w - label.Width)), h + 7));
        }
    }
}
