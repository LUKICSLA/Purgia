using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Purgia.Core.Analysis;
using Purgia.Core.Util;
using Purgia.Wpf.ViewModels;

namespace Purgia.Wpf.Controls;

/// <summary>Squarified treemap of one folder</summary>
public sealed class TreemapControl : FrameworkElement
{
    public static readonly DependencyProperty NodeProperty = DependencyProperty.Register(
        nameof(Node), typeof(DirNodeVm), typeof(TreemapControl),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender, (d, _) => ((TreemapControl)d).Invalidate()));

    public static readonly DependencyProperty DrillCommandProperty = DependencyProperty.Register(
        nameof(DrillCommand), typeof(ICommand), typeof(TreemapControl));

    public DirNodeVm? Node { get => (DirNodeVm?)GetValue(NodeProperty); set => SetValue(NodeProperty, value); }
    public ICommand? DrillCommand { get => (ICommand?)GetValue(DrillCommandProperty); set => SetValue(DrillCommandProperty, value); }

    private static readonly Color[] Palette =
    {
        Color.FromRgb(0x0B, 0x7A, 0x75), Color.FromRgb(0x25, 0x63, 0xEB), Color.FromRgb(0x7C, 0x3A, 0xED),
        Color.FromRgb(0xDB, 0x27, 0x77), Color.FromRgb(0xEA, 0x58, 0x0C), Color.FromRgb(0xCA, 0x8A, 0x04),
        Color.FromRgb(0x16, 0xA3, 0x4A), Color.FromRgb(0x08, 0x91, 0xB2), Color.FromRgb(0x4F, 0x46, 0xE5),
        Color.FromRgb(0xC0, 0x26, 0xD3),
    };

    private readonly List<(Rect Rect, DirNodeVm Item, Brush Fill)> _layout = new();
    private Size _layoutSize;
    private DirNodeVm? _hover;
    private readonly ToolTip _tip = new() { Placement = System.Windows.Controls.Primitives.PlacementMode.Mouse };

    public TreemapControl()
    {
        ClipToBounds = true;
        _tip.PlacementTarget = this;
        Cursor = Cursors.Hand;
        SizeChanged += (_, _) => Invalidate();
        Loaded += (_, _) => Services.ThemeManager.Changed += InvalidateVisual;
        Unloaded += (_, _) => Services.ThemeManager.Changed -= InvalidateVisual;
    }

    private void Invalidate()
    {
        _layout.Clear();
        _layoutSize = default;
        InvalidateVisual();
    }

    private void EnsureLayout()
    {
        var size = new Size(ActualWidth, ActualHeight);
        if (_layoutSize == size && _layout.Count > 0) return;
        _layout.Clear();
        _layoutSize = size;
        if (Node is null || size.Width < 4 || size.Height < 4) return;

        var items = Node.Children.Where(c => c.Size > 0).OrderByDescending(c => c.Size).ToList();
        if (items.Count == 0) return;

        double total = items.Sum(i => (double)i.Size);
        double area = size.Width * size.Height;
        var values = items.Select(i => i.Size / total * area).ToList();
        var rects = new List<Rect>();
        Squarify(values, 0, new Rect(size), rects);

        for (int i = 0; i < rects.Count && i < items.Count; i++)
            _layout.Add((rects[i], items[i], FillFor(items[i], i)));
    }

    private static Brush FillFor(DirNodeVm item, int index)
    {
        Color c = item.Kind switch
        {
            NodeKind.SmallFiles => Color.FromRgb(0x94, 0xA3, 0xB8),
            NodeKind.File => Palette[(Math.Abs(Path.GetExtension(item.Name).ToLowerInvariant().GetHashCode()) + 3) % Palette.Length],
            _ => Palette[index % Palette.Length],
        };
        var b = new LinearGradientBrush(Lighten(c, 0.18), c, 90);
        b.Freeze();
        return b;
    }

    private static Color Lighten(Color c, double f) => Color.FromRgb(
        (byte)(c.R + (255 - c.R) * f), (byte)(c.G + (255 - c.G) * f), (byte)(c.B + (255 - c.B) * f));

    /// <summary>Squarified algorithm (Bruls, Huizing, van Wijk)</summary>
    private static void Squarify(List<double> values, int start, Rect r, List<Rect> output)
    {
        while (start < values.Count)
        {
            if (r.Width <= 0 || r.Height <= 0)
            {
                for (int k = start; k < values.Count; k++) output.Add(new Rect(r.X, r.Y, 0, 0));
                return;
            }

            double side = Math.Min(r.Width, r.Height);
            int end = start;
            double sum = 0, worst = double.MaxValue;
            while (end < values.Count)
            {
                double newSum = sum + values[end];
                double w = Worst(values, start, end, newSum, side);
                if (w > worst) break;
                worst = w;
                sum = newSum;
                end++;
            }

            // lay out row [start, end)
            bool horizontal = r.Width >= r.Height; // the row runs along the shorter side
            double thickness = sum / side;
            double offset = 0;
            for (int k = start; k < end; k++)
            {
                double len = values[k] / thickness;
                output.Add(horizontal
                    ? new Rect(r.X, r.Y + offset, thickness, len)
                    : new Rect(r.X + offset, r.Y, len, thickness));
                offset += len;
            }

            r = horizontal
                ? new Rect(r.X + thickness, r.Y, Math.Max(0, r.Width - thickness), r.Height)
                : new Rect(r.X, r.Y + thickness, r.Width, Math.Max(0, r.Height - thickness));
            start = end;
        }
    }

    private static double Worst(List<double> values, int start, int endInclusive, double sum, double side)
    {
        double max = 0, min = double.MaxValue;
        for (int k = start; k <= endInclusive; k++)
        {
            max = Math.Max(max, values[k]);
            min = Math.Min(min, values[k]);
        }
        double s2 = side * side, sum2 = sum * sum;
        if (min <= 0 || sum2 <= 0) return double.MaxValue;
        return Math.Max(s2 * max / sum2, sum2 / (s2 * min));
    }

    protected override void OnRender(DrawingContext dc)
    {
        var card = Services.ThemeManager.Brush("CardBrush");
        dc.DrawRectangle(card, null, new Rect(0, 0, ActualWidth, ActualHeight));
        EnsureLayout();

        if (_layout.Count == 0)
        {
            var empty = Text(Node is null ? "Run an analysis – the usage map will appear here." : "The folder is empty.", 13, Services.ThemeManager.Brush("MutedBrush"));
            dc.DrawText(empty, new Point((ActualWidth - empty.Width) / 2, (ActualHeight - empty.Height) / 2));
            return;
        }

        var border = new Pen(card, 1.5);
        border.Freeze();
        var hoverPen = new Pen(Services.ThemeManager.Brush("TextBrush"), 2);
        hoverPen.Freeze();
        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;

        foreach (var (rect, item, fill) in _layout)
        {
            if (rect.Width < 1 || rect.Height < 1) continue;
            dc.DrawRectangle(fill, item == _hover ? hoverPen : border, rect);

            if (rect.Width > 56 && rect.Height > 30)
            {
                var name = Text(item.Name, 12, Brushes.White, FontWeights.SemiBold, dpi);
                name.MaxTextWidth = Math.Max(1, rect.Width - 10);
                name.MaxLineCount = 1;
                name.Trimming = TextTrimming.CharacterEllipsis;
                dc.DrawText(name, new Point(rect.X + 5, rect.Y + 4));

                if (rect.Height > 46)
                {
                    var sz = Text(item.SizeText, 11, new SolidColorBrush(Color.FromArgb(220, 255, 255, 255)), FontWeights.Normal, dpi);
                    sz.MaxTextWidth = Math.Max(1, rect.Width - 10);
                    sz.MaxLineCount = 1;
                    dc.DrawText(sz, new Point(rect.X + 5, rect.Y + 20));
                }
            }
        }
    }

    private FormattedText Text(string s, double size, Brush brush, FontWeight? weight = null, double dpi = 1.0) =>
        new(s, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
            new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, weight ?? FontWeights.Normal, FontStretches.Normal),
            size, brush, dpi);

    private DirNodeVm? HitTest(Point p)
    {
        foreach (var (rect, item, _) in _layout)
            if (rect.Contains(p)) return item;
        return null;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var hit = HitTest(e.GetPosition(this));
        if (hit == _hover) return;
        _hover = hit;
        if (hit is null)
        {
            _tip.IsOpen = false;
        }
        else
        {
            _tip.IsOpen = false;
            _tip.Content = $"{hit.Name}\n{hit.SizeText} · {hit.ShareText}" +
                           (hit.IsDirectory ? $" · {hit.FilesText} files\nClick to show its content" : "");
            _tip.IsOpen = true;
        }
        InvalidateVisual();
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        _hover = null;
        _tip.IsOpen = false;
        InvalidateVisual();
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        var hit = HitTest(e.GetPosition(this));
        if (hit is not null && DrillCommand?.CanExecute(hit) == true)
            DrillCommand.Execute(hit);
    }
}
