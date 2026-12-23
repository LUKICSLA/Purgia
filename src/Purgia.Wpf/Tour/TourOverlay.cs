using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using Purgia.Wpf.ViewModels;
using Path = System.Windows.Shapes.Path;

namespace Purgia.Wpf.Tour;

/// <summary>The guided tour: dims the main window, leaves the explained part lit and describes it in a box next to it.
/// Lies over the whole window, so nothing below can be clicked while it is open.</summary>
internal sealed class TourOverlay : Grid
{
    private readonly Grid _root;
    private readonly ListBox _menu;
    private readonly MainViewModel _main;
    private readonly Action _closed;
    private readonly IReadOnlyList<TourStep> _steps;
    private int _index = -1;

    private readonly Path _dim = new() { Fill = new SolidColorBrush(Color.FromArgb(0xA6, 0, 0, 0)) };
    private readonly Path _frame = new() { StrokeThickness = 2, IsHitTestVisible = false };
    private readonly Border _box = new()
    {
        Width = 460, Padding = new Thickness(22, 18, 22, 18), CornerRadius = new CornerRadius(12), BorderThickness = new Thickness(1),
        HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top,
    };
    private readonly Controls.GuideAvatar _guide = new() { Width = 72, Height = 72, Margin = new Thickness(-4, -4, 14, 0) };
    private readonly TextBlock _counter = new() { FontSize = 12 };
    private readonly TextBlock _title = new() { FontSize = 18, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 8) };
    private readonly TextBlock _text = new() { TextWrapping = TextWrapping.Wrap, LineHeight = 19 };
    private readonly StackPanel _pages = new();
    private readonly ScrollViewer _scroll = new() { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false };
    private readonly Button _skip = new() { Content = "Skip the tour", Padding = new Thickness(12, 6, 12, 6) };
    private readonly Button _back = new() { Content = "Back", Padding = new Thickness(14, 6, 14, 6), Margin = new Thickness(0, 0, 8, 0) };
    private readonly Button _next = new() { MinWidth = 90, Padding = new Thickness(14, 6, 14, 6) };

    private List<Rect> _shown = new();
    private Size _shownArea, _shownBox;

    /// <param name="root">Grid that fills the window; the overlay is added to it</param>
    /// <param name="menu">List of pages in the sidebar</param>
    public TourOverlay(Grid root, ListBox menu, MainViewModel main, Action closed)
    {
        _root = root;
        _menu = menu;
        _main = main;
        _closed = closed;
        _steps = TourContent.Build(main);
        _main.Menu.ShowAll = true; // every page is going to be pointed at

        SetColumnSpan(this, Math.Max(1, root.ColumnDefinitions.Count));
        SetRowSpan(this, Math.Max(1, root.RowDefinitions.Count));
        Panel.SetZIndex(this, 1000);
        KeyboardNavigation.SetTabNavigation(this, KeyboardNavigationMode.Cycle);
        KeyboardNavigation.SetDirectionalNavigation(this, KeyboardNavigationMode.None);

        _frame.SetResourceReference(Shape.StrokeProperty, "SidebarAccentBrush");
        _box.SetResourceReference(Border.BackgroundProperty, "CardBrush");
        _box.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
        _counter.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
        _title.SetResourceReference(TextBlock.ForegroundProperty, "TextBrush");
        _text.SetResourceReference(TextBlock.ForegroundProperty, "TextBrush");
        _next.SetResourceReference(StyleProperty, "AccentButton");
        AutomationProperties.SetLiveSetting(_title, AutomationLiveSetting.Assertive);

        var buttons = new DockPanel { Margin = new Thickness(0, 16, 0, 0), LastChildFill = false };
        DockPanel.SetDock(_skip, Dock.Left);
        DockPanel.SetDock(_next, Dock.Right);
        DockPanel.SetDock(_back, Dock.Right);
        buttons.Children.Add(_skip);
        buttons.Children.Add(_next);
        buttons.Children.Add(_back);

        var body = new StackPanel();
        body.Children.Add(_text);
        body.Children.Add(_pages);
        _scroll.Content = body;

        var panel = new DockPanel();
        var titles = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        titles.Children.Add(_counter);
        titles.Children.Add(_title);
        var head = new DockPanel { Margin = new Thickness(0, 0, 0, 4) };
        if (App.Settings.ShowGuide)
        {
            DockPanel.SetDock(_guide, Dock.Left);
            head.Children.Add(_guide);
        }
        head.Children.Add(titles);
        DockPanel.SetDock(head, Dock.Top);
        DockPanel.SetDock(buttons, Dock.Bottom);
        panel.Children.Add(head);
        panel.Children.Add(buttons);
        panel.Children.Add(_scroll);
        _box.Child = panel;

        Children.Add(_dim);
        Children.Add(_frame);
        Children.Add(_box);

        _skip.Click += (_, _) => Close();
        _back.Click += (_, _) => Go(_index - 1);
        _next.Click += (_, _) => Next();
        PreviewKeyDown += OnKey;
        LayoutUpdated += OnLayoutUpdated;

        _root.Children.Add(this);
        Go(0);
    }

    public string StepTitle => _steps[_index].Title;

    public void Next()
    {
        if (_index == _steps.Count - 1) Close();
        else Go(_index + 1);
    }

    /// <summary>Parts of the current step that are not in the window (self-test)</summary>
    public IEnumerable<string> MissingTargets() =>
        _steps[_index].Targets.Where(id => TourTarget.Find(_root, id) is null)
            .Concat(_steps[_index].Pages.Where(p => !_menu.Items.Contains(p.Page)).Select(p => p.Page.Title));

    public void Close()
    {
        if (!_root.Children.Contains(this)) return;
        LayoutUpdated -= OnLayoutUpdated;
        _root.Children.Remove(this);
        _main.Menu.ShowAll = false;
        _main.Navigate(_main.Dashboard);
        _closed();
    }

    private void OnKey(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Escape: Close(); break;
            case Key.Right or Key.PageDown when _index < _steps.Count - 1: Go(_index + 1); break;
            case Key.Left or Key.PageUp when _index > 0: Go(_index - 1); break;
            default: return;
        }
        e.Handled = true;
    }

    private void Go(int index)
    {
        _index = index;
        var step = _steps[index];
        if (step.Show is { } page) _main.Navigate(page);

        _counter.Text = $"{index + 1} of {_steps.Count}";
        _title.Text = step.Title;
        _text.Text = step.Text;
        _pages.Children.Clear();
        foreach (var p in step.Pages) _pages.Children.Add(PageRow(p));
        _scroll.ScrollToTop();
        bool last = index == _steps.Count - 1;
        _guide.Mood = index == 0 ? Controls.GuideMood.Hello : last ? Controls.GuideMood.Happy : Controls.GuideMood.Point;
        _back.Visibility = index > 0 ? Visibility.Visible : Visibility.Collapsed;
        _skip.Visibility = last ? Visibility.Collapsed : Visibility.Visible;
        _next.Content = last ? "Done" : index == 0 ? "Start" : "Next";
        AutomationProperties.SetName(_box, step.Title);

        // the menu scrolls in a small window - bring the whole group into view, the first item for sure
        if (step.Pages.Length > 0)
        {
            var ordered = step.Pages.Select(p => p.Page).OrderBy(p => _menu.Items.IndexOf(p)).ToList();
            _menu.ScrollIntoView(ordered[^1]);
            _menu.UpdateLayout();
            _menu.ScrollIntoView(ordered[0]);
        }

        // after the page of this stop is built
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
        {
            foreach (var id in step.Targets) TourTarget.Find(_root, id)?.BringIntoView();
            Arrange(force: true);
            _next.Focus();
        });
    }

    private static FrameworkElement PageRow(TourPage p)
    {
        var icon = new TextBlock { Text = p.Page.Glyph, FontSize = 15, Width = 28, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 1, 0, 0) };
        icon.SetResourceReference(StyleProperty, "Icon");
        icon.SetResourceReference(TextBlock.ForegroundProperty, "AccentBrush");
        var name = new TextBlock { Text = p.Page.Title, FontWeight = FontWeights.SemiBold };
        name.SetResourceReference(TextBlock.ForegroundProperty, "TextBrush");
        var purpose = new TextBlock { Text = p.Purpose, FontSize = 12, TextWrapping = TextWrapping.Wrap };
        purpose.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
        var texts = new StackPanel();
        texts.Children.Add(name);
        texts.Children.Add(purpose);
        var row = new DockPanel { Margin = new Thickness(0, 8, 0, 0) };
        DockPanel.SetDock(icon, Dock.Left);
        row.Children.Add(icon);
        row.Children.Add(texts);
        return row;
    }

    // the window was resized, the recommendations arrived, the live log opened…
    private void OnLayoutUpdated(object? sender, EventArgs e) => Arrange(force: false);

    /// <summary>Moves the lit part and the box; does nothing when nothing changed (it runs on every layout pass)</summary>
    private void Arrange(bool force)
    {
        if (_index < 0 || ActualWidth < 1 || ActualHeight < 1) return;
        var area = new Size(ActualWidth, ActualHeight);
        _box.MaxHeight = Math.Max(200, area.Height - 32);
        var box = new Size(_box.ActualWidth, _box.ActualHeight);
        var lit = TourLayout.Merge(LitParts(_steps[_index]));
        if (!force && area == _shownArea && box == _shownBox && lit.SequenceEqual(_shown)) return;
        _shown = lit;
        _shownArea = area;
        _shownBox = box;

        var holes = new GeometryGroup { FillRule = FillRule.Nonzero };
        foreach (var r in lit) holes.Children.Add(new RectangleGeometry(r, 8, 8));
        _dim.Data = new CombinedGeometry(GeometryCombineMode.Exclude, new RectangleGeometry(new Rect(area)), holes);
        _frame.Data = holes;

        Rect? around = lit.Count == 0 ? null : lit.Aggregate(Rect.Union);
        var at = TourLayout.Place(around, box, area);
        _box.Margin = new Thickness(at.X, at.Y, 0, 0);
    }

    private IEnumerable<Rect> LitParts(TourStep step)
    {
        var window = new Rect(0, 0, ActualWidth, ActualHeight);
        foreach (var id in step.Targets)
            if (TourTarget.Find(_root, id) is { } e) yield return Rect.Intersect(Bounds(e), window);
        if (step.Pages.Length == 0) yield break;
        var menu = Rect.Intersect(Bounds(_menu), window);
        foreach (var p in step.Pages)
            if (_menu.ItemContainerGenerator.ContainerFromItem(p.Page) is FrameworkElement { IsVisible: true } item)
                yield return Rect.Intersect(Bounds(item), menu); // items scrolled out of the menu are not lit
    }

    private Rect Bounds(FrameworkElement e) =>
        e.IsVisible && _root.IsAncestorOf(e) ? e.TransformToAncestor(_root).TransformBounds(new Rect(e.RenderSize)) : Rect.Empty;
}
