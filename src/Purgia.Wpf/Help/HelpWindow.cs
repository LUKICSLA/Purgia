using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

using Purgia.Wpf.Services;

namespace Purgia.Wpf.Help;

/// <summary>The built-in user guide: topics on the left, search across all topics (diacritics-insensitive, matches highlighted), links between topics with Back, and context opening (F1) at a topic and heading</summary>
internal sealed class HelpWindow : Window
{
    private static HelpWindow? _instance;

    private readonly TextBox _search = new() { Margin = new Thickness(0, 0, 0, 8) };
    private readonly TextBlock _searchHint = new() { FontSize = 12, Margin = new Thickness(2, 0, 0, 8), TextWrapping = TextWrapping.Wrap };
    private readonly ListBox _nav = new() { BorderThickness = new Thickness(0), Background = Brushes.Transparent };
    private readonly Button _back = new() { Content = "← Back", IsEnabled = false, Margin = new Thickness(0, 0, 0, 8), HorizontalAlignment = HorizontalAlignment.Left };
    private readonly FlowDocumentScrollViewer _viewer = new()
    {
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        IsToolBarVisible = false,
        Focusable = true,
    };
    private readonly Stack<string> _history = new();
    private readonly Dictionary<string, string> _plain;
    private HelpTopic? _current;
    private bool _syncingNav;

    /// <summary>Opens (or brings to front) the Help window at "topic" or "topic#heading"</summary>
    public static void Open(Window? near, string target)
    {
        if (_instance is null)
        {
            _instance = new HelpWindow();
            if (near is not null && near.IsVisible && near.WindowState == WindowState.Normal)
            {
                _instance.WindowStartupLocation = WindowStartupLocation.Manual;
                _instance.Left = near.Left + Math.Max(0, (near.ActualWidth - _instance.Width) / 2) + 40;
                _instance.Top = near.Top + 40;
            }
            _instance.Closed += (_, _) => _instance = null;
            _instance.Show();
        }
        if (_instance.WindowState == WindowState.Minimized) _instance.WindowState = WindowState.Normal;
        _instance.Navigate(target, addToHistory: _instance._current is not null);
        _instance.Activate();
    }

    /// <summary>Closes the Help window if it is open (when Purgia closes)</summary>
    public static void CloseIfOpen() => _instance?.Close();

    private HelpWindow()
    {
        Title = "Purgia Help";
        Width = 980;
        Height = Math.Min(720, SystemParameters.WorkArea.Height - 60);
        MinWidth = 640;
        MinHeight = 420;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        ShowInTaskbar = true;
        FontFamily = Application.Current.MainWindow?.FontFamily ?? new FontFamily("Segoe UI");
        FontSize = 13;
        SetResourceReference(BackgroundProperty, "WindowBgBrush");
        SetResourceReference(ForegroundProperty, "TextBrush");
        if (Application.Current.MainWindow?.Icon is { } icon) Icon = icon;

        _plain = HelpContent.Topics.ToDictionary(t => t.Id, t => HelpRenderer.RemoveDiacritics(t.Title + " " + HelpRenderer.PlainText(t.Markdown)));

        _back.Click += (_, _) => GoBack();
        _search.ToolTip = "Search all help topics";
        _search.TextChanged += (_, _) => ApplySearch();
        _searchHint.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
        _searchHint.Text = "Type to search all topics.";

        foreach (var t in HelpContent.Topics) _nav.Items.Add(NavItem(t));
        _nav.SelectionChanged += (_, _) =>
        {
            if (_syncingNav || _nav.SelectedItem is not ListBoxItem { Tag: HelpTopic t } || t == _current) return;
            Navigate(t.Id, addToHistory: true);
        };

        var left = new DockPanel { Margin = new Thickness(12, 14, 12, 12) };
        var tour = new Button { Content = "Take the tour", Margin = new Thickness(0, 0, 0, 8), HorizontalAlignment = HorizontalAlignment.Right, ToolTip = "Shows in the main window what each page is for" };
        tour.Click += (_, _) => StartTour();
        var top = new StackPanel();
        var firstRow = new Grid();
        firstRow.Children.Add(_back);
        firstRow.Children.Add(tour);
        top.Children.Add(firstRow);
        top.Children.Add(_search);
        top.Children.Add(_searchHint);
        DockPanel.SetDock(top, Dock.Top);
        left.Children.Add(top);
        left.Children.Add(new ScrollViewer { Content = _nav, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });

        var leftBorder = new Border { Width = 260, BorderThickness = new Thickness(0, 0, 1, 0), Child = left };
        leftBorder.SetResourceReference(Border.BackgroundProperty, "SubtleBgBrush");
        leftBorder.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");

        var root = new DockPanel();
        DockPanel.SetDock(leftBorder, Dock.Left);
        root.Children.Add(leftBorder);
        root.Children.Add(_viewer);
        Content = root;

        PreviewKeyDown += OnKey;
        PreviewMouseDown += (_, e) => { if (e.ChangedButton == MouseButton.XButton1) { GoBack(); e.Handled = true; } };
        Loaded += (_, _) => _search.Focus();
    }

    /// <summary>The guided tour runs in the main window</summary>
    private void StartTour()
    {
        if (Application.Current.MainWindow is not MainWindow { IsVisible: true } main) return;
        Close();
        if (main.WindowState == WindowState.Minimized) main.WindowState = WindowState.Normal;
        main.Activate();
        main.StartTour();
    }

    private static ListBoxItem NavItem(HelpTopic t)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(2, 3, 2, 3) };
        row.Children.Add(new TextBlock { Text = t.Icon, Style = (Style)Application.Current.Resources["Icon"], FontSize = 14, Width = 26 });
        row.Children.Add(new TextBlock { Text = t.Title, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap });
        return new ListBoxItem { Content = row, Tag = t, ToolTip = t.Title };
    }

    /// <summary>Shows "topic", "topic#anchor", "topic:topic#anchor" or opens an http(s) link in the browser</summary>
    private void Navigate(string target, bool addToHistory)
    {
        if (target.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || target.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            OpenExternal(target);
            return;
        }
        if (target.StartsWith("topic:", StringComparison.Ordinal)) target = target["topic:".Length..];
        var parts = target.Split('#', 2);
        var topic = HelpContent.Get(parts[0]);
        string? anchor = parts.Length > 1 ? parts[1] : null;

        if (addToHistory && _current is not null && (topic != _current || anchor is not null))
        {
            _history.Push(_current.Id);
            _back.IsEnabled = true;
        }
        ShowTopic(topic, anchor);
    }

    private void GoBack()
    {
        if (_history.Count == 0) return;
        ShowTopic(HelpContent.Get(_history.Pop()), null);
        _back.IsEnabled = _history.Count > 0;
    }

    /// <summary>Renders a topic (with the current search highlighted) and scrolls to the anchor or the top</summary>
    private void ShowTopic(HelpTopic topic, string? anchor)
    {
        _current = topic;
        var rendered = HelpRenderer.Render(topic.Markdown, _search.Text, target => Navigate(target, addToHistory: true));
        rendered.Document.FontFamily = FontFamily;
        _viewer.Document = rendered.Document;
        Title = $"{topic.Title} – Purgia Help";

        _syncingNav = true;
        _nav.SelectedItem = _nav.Items.Cast<ListBoxItem>().FirstOrDefault(i => ReferenceEquals(i.Tag, topic));
        _nav.ScrollIntoView(_nav.SelectedItem);
        _syncingNav = false;

        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
        {
            if (anchor is not null && rendered.Anchors.TryGetValue(anchor, out var block)) block.BringIntoView();
            else if (FindScrollViewer(_viewer) is { } sv) sv.ScrollToTop();
        });
    }

    /// <summary>Filters the topic list to topics containing the search text and re-highlights the open topic</summary>
    private void ApplySearch()
    {
        string q = HelpRenderer.RemoveDiacritics(_search.Text.Trim());
        int visible = 0;
        foreach (ListBoxItem item in _nav.Items)
        {
            var t = (HelpTopic)item.Tag;
            bool match = q.Length == 0 || _plain[t.Id].Contains(q, StringComparison.OrdinalIgnoreCase);
            item.Visibility = match ? Visibility.Visible : Visibility.Collapsed;
            if (match) visible++;
        }
        _searchHint.Text = q.Length == 0 ? "Type to search all topics."
            : visible == 0 ? "Nothing found – try another word."
            : $"Found in {visible} topic{(visible == 1 ? "" : "s")}.";

        if (_current is null) return;
        bool currentMatches = q.Length == 0 || _plain[_current.Id].Contains(q, StringComparison.OrdinalIgnoreCase);
        if (!currentMatches && _nav.Items.Cast<ListBoxItem>().FirstOrDefault(i => i.Visibility == Visibility.Visible) is { Tag: HelpTopic first })
            ShowTopic(first, null);
        else
            ShowTopic(_current, null);
    }

    private void OnKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            if (_search.Text.Length > 0 && _search.IsKeyboardFocusWithin) _search.Clear();
            else Close();
            e.Handled = true;
        }
        else if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control)
        {
            _search.Focus();
            _search.SelectAll();
            e.Handled = true;
        }
        else if ((e.Key == Key.Left && Keyboard.Modifiers == ModifierKeys.Alt) || (e.Key == Key.Back && !_search.IsKeyboardFocusWithin))
        {
            GoBack();
            e.Handled = true;
        }
        else if (e.Key == Key.Enter && _search.IsKeyboardFocusWithin)
        {
            _viewer.Focus();
            e.Handled = true;
        }
    }

    private void OpenExternal(string url)
    {
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            Dialogs.Error("Could not open the link:\n" + url, "Purgia Help");
        }
    }

    private static ScrollViewer? FindScrollViewer(DependencyObject root)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is ScrollViewer sv) return sv;
            if (FindScrollViewer(child) is { } found) return found;
        }
        return null;
    }
}
