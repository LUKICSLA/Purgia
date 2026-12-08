using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using Purgia.Wpf.Services;

namespace Purgia.Wpf;

/// <summary>Resource keys of the app's theme used by <see cref="WhatsNewWindow"/> (all looked up with DynamicResource, so theme switches apply)</summary>
internal sealed record WhatsNewTheme(
    string Background,
    string Surface,
    string Border,
    string Text,
    string Muted,
    string Link,
    string? PrimaryButtonStyle = null,
    string? SecondaryButtonStyle = null,
    string? FontFamilyKey = null,
    string? AccentStrip = null,
    bool CustomChrome = false);

/// <summary>"What's new" window shown after an update: the release notes (Markdown) of the installed version</summary>
internal sealed class WhatsNewWindow : Window
{
    /// <summary>Shows the window modally over <paramref name="owner"/>; <paramref name="repoUrl"/> (https://github.com/owner/repo) adds commit links and a releases button</summary>
    public static void ShowFor(Window? owner, string appName, WhatsNewInfo info, WhatsNewTheme theme, string? repoUrl = null)
    {
        try
        {
            new WhatsNewWindow(owner, appName, info, theme, repoUrl).ShowDialog();
        }
        catch
        {
            // never let the changelog break the start of the app
        }
    }

    private WhatsNewWindow(Window? owner, string appName, WhatsNewInfo info, WhatsNewTheme t, string? repoUrl)
    {
        if (owner is { IsVisible: true })
        {
            Owner = owner;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
        }
        else WindowStartupLocation = WindowStartupLocation.CenterScreen;

        repoUrl = repoUrl?.Trim().TrimEnd('/');
        if (repoUrl is not null && !repoUrl.StartsWith("https://github.com/", StringComparison.OrdinalIgnoreCase)) repoUrl = null;

        Title = $"What's new – {appName}";
        Width = 660;
        Height = 580;
        MinWidth = 440;
        MinHeight = 340;
        ShowInTaskbar = Owner is null;
        FontSize = 13;
        UseLayoutRounding = true;
        TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);
        if (t.FontFamilyKey is not null) SetResourceReference(FontFamilyProperty, t.FontFamilyKey);
        else if (owner is not null) FontFamily = owner.FontFamily;
        SetResourceReference(ForegroundProperty, t.Text);

        // header
        var header = new StackPanel { Margin = new Thickness(0, 0, 0, 12), Background = Brushes.Transparent };
        header.Children.Add(new TextBlock
        {
            Text = $"What's new in {appName} {info.Version}",
            FontSize = 18,
            FontWeight = FontWeights.SemiBold,
            TextWrapping = TextWrapping.Wrap
        });
        var subtitle = new TextBlock
        {
            Text = (info.JustUpdated, info.PreviousVersion) switch
            {
                (true, { } previous) => $"{appName} was updated from {previous}. Here is what changed:",
                (true, null) => $"{appName} was updated. Here is what changed:",
                (false, { } previous) => $"Changes in the last update (from {previous}):",
                _ => "Changes in this version:"
            },
            Margin = new Thickness(0, 4, 0, 0),
            TextWrapping = TextWrapping.Wrap
        };
        subtitle.SetResourceReference(TextBlock.ForegroundProperty, t.Muted);
        header.Children.Add(subtitle);
        DockPanel.SetDock(header, Dock.Top);

        // buttons
        var buttons = new DockPanel { LastChildFill = false, Margin = new Thickness(0, 14, 0, 0) };
        var close = new Button { Content = "Close", IsDefault = true, IsCancel = true, MinWidth = 96 };
        if (t.PrimaryButtonStyle is not null) close.SetResourceReference(StyleProperty, t.PrimaryButtonStyle);
        close.Click += (_, _) => Close();
        DockPanel.SetDock(close, Dock.Right);
        buttons.Children.Add(close);
        if (repoUrl is not null)
        {
            var releases = new Button { Content = "All releases on GitHub", MinWidth = 96 };
            if (t.SecondaryButtonStyle is not null) releases.SetResourceReference(StyleProperty, t.SecondaryButtonStyle);
            releases.Click += (_, _) => OpenUrl(repoUrl + "/releases");
            DockPanel.SetDock(releases, Dock.Left);
            buttons.Children.Add(releases);
        }
        DockPanel.SetDock(buttons, Dock.Bottom);

        // notes
        var document = MarkdownDocument.Build(info.Markdown, t, repoUrl is null ? null : repoUrl + "/commit/");
        if (t.FontFamilyKey is not null) document.SetResourceReference(FlowDocument.FontFamilyProperty, t.FontFamilyKey);
        else document.FontFamily = FontFamily;
        var viewer = new FlowDocumentScrollViewer
        {
            Document = document,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            IsToolBarVisible = false,
            Focusable = false
        };
        var frame = new Border
        {
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(2),
            Child = viewer
        };
        frame.SetResourceReference(Border.BackgroundProperty, t.Surface);
        frame.SetResourceReference(Border.BorderBrushProperty, t.Border);

        var layout = new DockPanel();
        layout.Children.Add(header);
        layout.Children.Add(buttons);
        layout.Children.Add(frame);

        if (t.CustomChrome)
        {
            // borderless rounded card like the app's own dialogs
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            ResizeMode = ResizeMode.NoResize;
            header.Cursor = Cursors.SizeAll;
            header.MouseLeftButtonDown += (_, e) => { if (e.ButtonState == MouseButtonState.Pressed) DragMove(); };

            var grid = new Grid();
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(t.AccentStrip is null ? 0 : 4) });
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            if (t.AccentStrip is not null)
            {
                var strip = new Border { CornerRadius = new CornerRadius(16, 16, 0, 0) };
                strip.SetResourceReference(Border.BackgroundProperty, t.AccentStrip);
                grid.Children.Add(strip);
            }
            layout.Margin = new Thickness(26, 20, 26, 20);
            Grid.SetRow(layout, 1);
            grid.Children.Add(layout);

            var card = new Border
            {
                Margin = new Thickness(18),
                CornerRadius = new CornerRadius(16),
                BorderThickness = new Thickness(1),
                Child = grid,
                Effect = new DropShadowEffect { BlurRadius = 28, ShadowDepth = 6, Opacity = 0.35, Color = Colors.Black }
            };
            card.SetResourceReference(Border.BackgroundProperty, t.Background);
            card.SetResourceReference(Border.BorderBrushProperty, t.Border);
            Content = card;
        }
        else
        {
            ResizeMode = ResizeMode.CanResizeWithGrip;
            SetResourceReference(BackgroundProperty, t.Background);
            layout.Margin = new Thickness(20, 18, 20, 18);
            Content = layout;
        }

        Loaded += (_, _) => close.Focus();
    }

    internal static void OpenUrl(string url)
    {
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
        catch { /* no browser */ }
    }
}

/// <summary>
/// Small Markdown -> FlowDocument converter for release notes: headings, paragraphs, bullet and numbered lists, quotes,
/// rules, code blocks, **bold**, *italic*, `code`, [links](https://…), bare URLs and a trailing commit hash "(abc1234)"
/// </summary>
internal static class MarkdownDocument
{
    private static readonly Regex InlinePattern = new(
        @"\*\*(?<b>.+?)\*\*" +
        @"|`(?<c>[^`]+)`" +
        @"|\[(?<lt>[^\]]+)\]\((?<lu>[^)\s]+)\)" +
        @"|(?<url>https?://[^\s<>()]+[^\s<>().,;:!?])" +
        @"|(?<![\w*])\*(?<i>[^*\s](?:[^*]*[^*\s])?)\*(?![\w*])" +
        @"|(?<![\w_])_(?<i2>[^_\s](?:[^_]*[^_\s])?)_(?![\w_])",
        RegexOptions.Compiled);
    private static readonly Regex TrailingHash = new(@"\s*\((?<h>[0-9a-f]{7,40})\)\s*$", RegexOptions.Compiled);
    private static readonly Regex ListItemPattern = new(@"^(?<indent>\s*)(?<marker>[-*+]|\d{1,3}[.)])\s+(?<text>.*)$", RegexOptions.Compiled);
    private static readonly Regex HeadingPattern = new(@"^(?<level>#{1,6})\s+(?<text>.*?)\s*#*\s*$", RegexOptions.Compiled);
    private static readonly Regex RulePattern = new(@"^(?:-{3,}|\*{3,}|_{3,})$", RegexOptions.Compiled);
    private static readonly FontFamily Mono = new("Cascadia Mono, Consolas, Courier New");

    public static FlowDocument Build(string markdown, WhatsNewTheme t, string? commitUrlBase)
    {
        var doc = new FlowDocument
        {
            PagePadding = new Thickness(18, 14, 18, 14),
            FontSize = 13,
            TextAlignment = TextAlignment.Left,
            Background = Brushes.Transparent
        };
        doc.SetResourceReference(FlowDocument.ForegroundProperty, t.Text);

        List? list = null;
        bool listOrdered = false;
        Paragraph? lastItem = null;
        var paragraph = new StringBuilder();
        StringBuilder? code = null;

        void FlushParagraph()
        {
            if (paragraph.Length == 0) return;
            var p = new Paragraph { Margin = new Thickness(0, 0, 0, 8) };
            AddInlines(p.Inlines, paragraph.ToString(), t, commitUrlBase);
            doc.Blocks.Add(p);
            paragraph.Clear();
        }
        void EndList()
        {
            list = null;
            lastItem = null;
        }

        foreach (var raw in markdown.Replace("\uFEFF", "").Replace("\r\n", "\n").Split('\n'))
        {
            var line = raw.TrimEnd();
            var trimmed = line.Trim();

            if (code is not null)
            {
                if (trimmed.StartsWith("```", StringComparison.Ordinal))
                {
                    doc.Blocks.Add(CodeBlock(code.ToString().TrimEnd('\n'), t));
                    code = null;
                }
                else code.Append(line).Append('\n');
                continue;
            }
            if (trimmed.StartsWith("```", StringComparison.Ordinal))
            {
                FlushParagraph();
                EndList();
                code = new StringBuilder();
                continue;
            }
            if (trimmed.Length == 0)
            {
                FlushParagraph();
                EndList();
                continue;
            }
            if (trimmed.StartsWith("<!--", StringComparison.Ordinal)) continue;

            var heading = HeadingPattern.Match(trimmed);
            if (heading.Success)
            {
                FlushParagraph();
                EndList();
                int level = heading.Groups["level"].Value.Length;
                var h = new Paragraph
                {
                    FontSize = level switch { 1 => 19, 2 => 16.5, 3 => 14.5, _ => 13.5 },
                    FontWeight = FontWeights.SemiBold,
                    Margin = new Thickness(0, doc.Blocks.Count == 0 ? 0 : 14, 0, 6)
                };
                AddInlines(h.Inlines, heading.Groups["text"].Value, t, commitUrlBase);
                doc.Blocks.Add(h);
                continue;
            }
            if (RulePattern.IsMatch(trimmed))
            {
                FlushParagraph();
                EndList();
                var rule = new Border { Height = 1, Margin = new Thickness(0, 6, 0, 10) };
                rule.SetResourceReference(Border.BackgroundProperty, t.Border);
                doc.Blocks.Add(new BlockUIContainer(rule));
                continue;
            }

            var item = ListItemPattern.Match(line);
            if (item.Success)
            {
                FlushParagraph();
                bool ordered = char.IsDigit(item.Groups["marker"].Value[0]);
                int level = item.Groups["indent"].Value.Replace("\t", "  ").Length / 2;
                if (list is null || (level == 0 && ordered != listOrdered))
                {
                    list = new List
                    {
                        MarkerStyle = ordered ? TextMarkerStyle.Decimal : TextMarkerStyle.Disc,
                        Margin = new Thickness(0, 0, 0, 8),
                        Padding = new Thickness(22, 0, 0, 0)
                    };
                    listOrdered = ordered;
                    doc.Blocks.Add(list);
                }
                lastItem = new Paragraph { Margin = new Thickness(0, 0, 0, 3) };
                AddInlines(lastItem.Inlines, item.Groups["text"].Value, t, commitUrlBase);
                var listItem = new ListItem(lastItem);
                if (level > 0) listItem.Margin = new Thickness(level * 18, 0, 0, 0);
                list.ListItems.Add(listItem);
                continue;
            }
            if (lastItem is not null && char.IsWhiteSpace(line[0]))
            {
                // wrapped continuation of a list item
                lastItem.Inlines.Add(new Run(" "));
                AddInlines(lastItem.Inlines, trimmed, t, commitUrlBase);
                continue;
            }
            EndList();

            if (trimmed.StartsWith('>'))
            {
                FlushParagraph();
                var quote = new Paragraph
                {
                    Margin = new Thickness(0, 0, 0, 8),
                    Padding = new Thickness(10, 2, 0, 2),
                    BorderThickness = new Thickness(3, 0, 0, 0)
                };
                quote.SetResourceReference(Paragraph.BorderBrushProperty, t.Border);
                quote.SetResourceReference(Paragraph.ForegroundProperty, t.Muted);
                AddInlines(quote.Inlines, trimmed.TrimStart('>').Trim(), t, commitUrlBase);
                doc.Blocks.Add(quote);
                continue;
            }

            if (paragraph.Length > 0) paragraph.Append(' ');
            paragraph.Append(trimmed);
        }
        FlushParagraph();
        if (code is not null) doc.Blocks.Add(CodeBlock(code.ToString().TrimEnd('\n'), t));
        return doc;
    }

    private static Paragraph CodeBlock(string text, WhatsNewTheme t)
    {
        var p = new Paragraph { FontFamily = Mono, FontSize = 12, Padding = new Thickness(10, 8, 10, 8), Margin = new Thickness(0, 0, 0, 8) };
        p.SetResourceReference(Paragraph.BackgroundProperty, t.Border);
        var lines = text.Split('\n');
        for (int i = 0; i < lines.Length; i++)
        {
            if (i > 0) p.Inlines.Add(new LineBreak());
            p.Inlines.Add(new Run(lines[i]));
        }
        return p;
    }

    /// <summary>Inline formatting; a trailing "(abc1234)" commit hash becomes a small muted link to the commit</summary>
    private static void AddInlines(InlineCollection target, string text, WhatsNewTheme t, string? commitUrlBase)
    {
        string? hash = null;
        var hashMatch = TrailingHash.Match(text);
        if (hashMatch.Success)
        {
            hash = hashMatch.Groups["h"].Value;
            text = text[..hashMatch.Index];
        }

        int pos = 0;
        foreach (Match m in InlinePattern.Matches(text))
        {
            if (m.Index > pos) target.Add(new Run(text[pos..m.Index]));
            if (m.Groups["b"].Success) target.Add(new Bold(new Run(m.Groups["b"].Value)));
            else if (m.Groups["c"].Success)
            {
                var run = new Run(m.Groups["c"].Value) { FontFamily = Mono, FontSize = 12 };
                run.SetResourceReference(TextElement.BackgroundProperty, t.Border);
                target.Add(run);
            }
            else if (m.Groups["lt"].Success) target.Add(Link(m.Groups["lt"].Value, m.Groups["lu"].Value, t));
            else if (m.Groups["url"].Success) target.Add(Link(m.Groups["url"].Value, m.Groups["url"].Value, t));
            else if (m.Groups["i"].Success) target.Add(new Italic(new Run(m.Groups["i"].Value)));
            else if (m.Groups["i2"].Success) target.Add(new Italic(new Run(m.Groups["i2"].Value)));
            pos = m.Index + m.Length;
        }
        if (pos < text.Length) target.Add(new Run(text[pos..]));

        if (hash is not null)
        {
            target.Add(new Run("  "));
            Inline h = commitUrlBase is not null ? Link(hash, commitUrlBase + hash, t, muted: true) : new Run(hash);
            h.FontFamily = Mono;
            h.FontSize = 11;
            if (commitUrlBase is null) h.SetResourceReference(TextElement.ForegroundProperty, t.Muted);
            target.Add(h);
        }
    }

    private static Inline Link(string text, string url, WhatsNewTheme t, bool muted = false)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp))
            return new Run(text);
        var link = new Hyperlink(new Run(text)) { ToolTip = url, Cursor = Cursors.Hand };
        link.SetResourceReference(TextElement.ForegroundProperty, muted ? t.Muted : t.Link);
        if (muted) link.TextDecorations = null;
        link.Click += (_, _) => WhatsNewWindow.OpenUrl(uri.AbsoluteUri);
        return link;
    }
}
