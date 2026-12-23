using System.Windows;

namespace Purgia.Wpf.Tour;

/// <summary>Where the tour's text box goes (pure geometry)</summary>
internal static class TourLayout
{
    private const double Gap = 14, Edge = 16;

    /// <summary>Top left corner of a box of <paramref name="size"/>: next to the target where it fits (right, below, left, above),
    /// otherwise in the bottom right corner; without a target in the middle</summary>
    public static Point Place(Rect? target, Size size, Size area)
    {
        double maxX = Math.Max(Edge, area.Width - size.Width - Edge), maxY = Math.Max(Edge, area.Height - size.Height - Edge);
        double X(double x) => Math.Clamp(x, Edge, maxX);
        double Y(double y) => Math.Clamp(y, Edge, maxY);
        if (target is not { IsEmpty: false } t) return new Point(X((area.Width - size.Width) / 2), Y((area.Height - size.Height) / 2));
        if (t.Right + Gap + size.Width + Edge <= area.Width) return new Point(t.Right + Gap, Y(t.Top));
        if (t.Bottom + Gap + size.Height + Edge <= area.Height) return new Point(X(t.Right - size.Width), t.Bottom + Gap);
        if (t.Left - Gap - size.Width >= Edge) return new Point(t.Left - Gap - size.Width, Y(t.Top));
        if (t.Top - Gap - size.Height >= Edge) return new Point(X(t.Right - size.Width), t.Top - Gap - size.Height);
        return new Point(maxX, maxY);
    }

    /// <summary>Joins menu items that follow each other into one frame</summary>
    public static List<Rect> Merge(IEnumerable<Rect> rects)
    {
        var result = new List<Rect>();
        foreach (var r in rects.Where(r => !r.IsEmpty && r.Width > 1 && r.Height > 1).OrderBy(r => r.Top))
        {
            if (result.Count > 0 && r.Top - result[^1].Bottom <= 2 && Math.Abs(r.Left - result[^1].Left) < 2) result[^1] = Rect.Union(result[^1], r);
            else result.Add(r);
        }
        return result;
    }
}
