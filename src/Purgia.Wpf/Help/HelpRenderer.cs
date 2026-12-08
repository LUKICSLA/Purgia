using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;

namespace Purgia.Wpf.Help;

/// <summary>Turns the help Markdown subset (see <see cref="HelpContent"/>) into a themed WPF <see cref="FlowDocument"/></summary>
internal static partial class HelpRenderer
{
    /// <summary>A rendered topic: the document and its headings by anchor (slug) for "topic#anchor" links</summary>
    internal sealed record Rendered(FlowDocument Document, IReadOnlyDictionary<string, Block> Anchors, int Matches);

    [GeneratedRegex(@"\*\*(?<b>.+?)\*\*|`(?<c>[^`]+)`|\[(?<lt>[^\]]+)\]\((?<lu>[^)\s]+)\)|(?<url>https?://[^\s)]+)|(?<!\w)\*(?<i>[^*\s][^*]*?)\*(?!\w)")]
    private static partial Regex InlineRegex();

    [GeneratedRegex(@"^(?<n>\d+)\.\s+(?<t>.*)$")]
    private static partial Regex NumberedRegex();

    /// <summary>Renders <paramref name="markdown"/>; links call <paramref name="navigate"/> with "topic:id#anchor" or a URL</summary>
    public static Rendered Render(string markdown, string? highlight, Action<string> navigate)
    {
        var doc = new FlowDocument
        {
            PagePadding = new Thickness(32, 24, 32, 32),
            FontSize = 14,
            LineHeight = 21,
            TextAlignment = TextAlignment.Left,
            ColumnWidth = double.PositiveInfinity,
            IsHyphenationEnabled = false,
        };
        doc.SetResourceReference(TextElement.ForegroundProperty, "TextBrush");
        doc.SetResourceReference(FlowDocument.BackgroundProperty, "WindowBgBrush");

        var anchors = new Dictionary<string, Block>(StringComparer.Ordinal);
        var ctx = new Context(highlight, navigate);
        var lines = markdown.Replace("\r\n", "\n").Split('\n');

        for (int i = 0; i < lines.Length;)
        {
            string line = lines[i];
            string t = line.Trim();
            if (t.Length == 0) { i++; continue; }

            // headings
            if (t.StartsWith('#'))
            {
                int level = t.TakeWhile(c => c == '#').Count();
                string text = t[level..].Trim();
                var p = new Paragraph
                {
                    FontWeight = level == 3 ? FontWeights.SemiBold : FontWeights.Bold,
                    FontSize = level switch { 1 => 26, 2 => 19, _ => 15.5 },
                    Margin = new Thickness(0, level == 1 ? 0 : level == 2 ? 22 : 16, 0, level == 1 ? 12 : 6),
                    LineHeight = level == 1 ? 32 : 24,
                };
                AddInlines(p.Inlines, text, ctx);
                string slug = Slug(text);
                if (slug.Length > 0 && !anchors.ContainsKey(slug)) anchors[slug] = p;
                doc.Blocks.Add(p);
                i++;
                continue;
            }

            // tables
            if (t.StartsWith('|'))
            {
                var rows = new List<string[]>();
                while (i < lines.Length && lines[i].Trim().StartsWith('|'))
                {
                    var cells = lines[i].Trim().Trim('|').Split('|').Select(c => c.Trim()).ToArray();
                    if (!cells.All(c => c.Length > 0 && c.All(ch => ch is '-' or ':'))) rows.Add(cells);
                    i++;
                }
                doc.Blocks.Add(BuildTable(rows, ctx));
                continue;
            }

            // callouts: > [!TIP] > text …
            if (t.StartsWith('>'))
            {
                var body = new List<string>();
                while (i < lines.Length && lines[i].Trim().StartsWith('>'))
                {
                    body.Add(lines[i].Trim()[1..].Trim());
                    i++;
                }
                doc.Blocks.Add(BuildCallout(body, ctx));
                continue;
            }

            // lists
            bool bullet = t.StartsWith("- ", StringComparison.Ordinal);
            if (bullet || NumberedRegex().IsMatch(t))
            {
                var list = new List
                {
                    MarkerStyle = bullet ? TextMarkerStyle.Disc : TextMarkerStyle.Decimal,
                    Margin = new Thickness(0, 4, 0, 10),
                    Padding = new Thickness(24, 0, 0, 0),
                };
                while (i < lines.Length)
                {
                    string lt = lines[i].Trim();
                    string? itemText = null;
                    if (bullet && lt.StartsWith("- ", StringComparison.Ordinal)) itemText = lt[2..];
                    else if (!bullet && NumberedRegex().Match(lt) is { Success: true } m) itemText = m.Groups["t"].Value;
                    if (itemText is null) break;
                    var p = new Paragraph { Margin = new Thickness(0, 2, 0, 2) };
                    AddInlines(p.Inlines, itemText, ctx);
                    list.ListItems.Add(new ListItem(p));
                    i++;
                }
                doc.Blocks.Add(list);
                continue;
            }

            // paragraph: consecutive plain lines
            var sb = new StringBuilder();
            while (i < lines.Length)
            {
                string pt = lines[i].Trim();
                if (pt.Length == 0 || pt.StartsWith('#') || pt.StartsWith('|') || pt.StartsWith('>')
                    || pt.StartsWith("- ", StringComparison.Ordinal) || NumberedRegex().IsMatch(pt)) break;
                if (sb.Length > 0) sb.Append(' ');
                sb.Append(pt);
                i++;
            }
            var para = new Paragraph { Margin = new Thickness(0, 0, 0, 10) };
            AddInlines(para.Inlines, sb.ToString(), ctx);
            doc.Blocks.Add(para);
        }

        return new Rendered(doc, anchors, ctx.Matches);
    }

    /// <summary>Plain text of a topic for searching (Markdown marks removed, diacritics kept)</summary>
    public static string PlainText(string markdown) =>
        InlineRegex().Replace(markdown, m =>
            m.Groups["b"].Success ? m.Groups["b"].Value :
            m.Groups["c"].Success ? m.Groups["c"].Value :
            m.Groups["lt"].Success ? m.Groups["lt"].Value :
            m.Groups["i"].Success ? m.Groups["i"].Value : m.Value)
        .Replace("#", "").Replace("|", " ").Replace("> [!", "");

    /// <summary>Anchor id of a heading: lower case, letters and digits, other runs → '-' ("Updates &amp; logs" → "updates-logs")</summary>
    public static string Slug(string text)
    {
        var sb = new StringBuilder();
        foreach (char ch in RemoveDiacritics(PlainText(text)).ToLowerInvariant())
        {
            if (char.IsLetterOrDigit(ch)) sb.Append(ch);
            else if (sb.Length > 0 && sb[^1] != '-') sb.Append('-');
        }
        return sb.ToString().Trim('-');
    }

    /// <summary>"č" → "c" etc., for diacritics-insensitive search and slugs</summary>
    public static string RemoveDiacritics(string s)
    {
        var normalized = s.Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(normalized.Length);
        foreach (char ch in normalized)
            if (CharUnicodeInfo.GetUnicodeCategory(ch) != UnicodeCategory.NonSpacingMark) sb.Append(ch);
        return sb.ToString().Normalize(NormalizationForm.FormC);
    }

    // Blocks

    private static Block BuildTable(List<string[]> rows, Context ctx)
    {
        var table = new Table { CellSpacing = 0, Margin = new Thickness(0, 6, 0, 14), BorderThickness = new Thickness(1) };
        table.SetResourceReference(Table.BorderBrushProperty, "BorderBrush");
        int columns = rows.Count == 0 ? 0 : rows.Max(r => r.Length);
        for (int c = 0; c < columns; c++)
            table.Columns.Add(new TableColumn { Width = c == 0 ? new GridLength(1, GridUnitType.Star) : new GridLength(1.6, GridUnitType.Star) });
        var group = new TableRowGroup();
        for (int r = 0; r < rows.Count; r++)
        {
            var row = new TableRow();
            if (r == 0) row.SetResourceReference(TableRow.BackgroundProperty, "SubtleBgBrush");
            for (int c = 0; c < columns; c++)
            {
                var p = new Paragraph { Margin = new Thickness(0) };
                if (r == 0) p.FontWeight = FontWeights.SemiBold;
                AddInlines(p.Inlines, c < rows[r].Length ? rows[r][c] : "", ctx);
                var cell = new TableCell(p) { Padding = new Thickness(10, 6, 10, 6), BorderThickness = new Thickness(0, r == 0 ? 0 : 1, 0, 0) };
                cell.SetResourceReference(TableCell.BorderBrushProperty, "BorderBrush");
                row.Cells.Add(cell);
            }
            group.Rows.Add(row);
        }
        table.RowGroups.Add(group);
        return table;
    }

    private static Block BuildCallout(List<string> body, Context ctx)
    {
        string kind = "NOTE";
        if (body.Count > 0 && body[0].StartsWith("[!", StringComparison.Ordinal) && body[0].EndsWith(']'))
        {
            kind = body[0][2..^1].ToUpperInvariant();
            body.RemoveAt(0);
        }
        var (label, icon, fore, back) = kind switch
        {
            "TIP" => ("Tip", "\uEA80", "SuccessBrush", "SuccessSoftBrush"),
            "IMPORTANT" => ("Important", "\uE7C1", "AccentBrush", "AccentSoftBrush"),
            "WARNING" => ("Warning", "\uE7BA", "WarningBrush", "WarningSoftBrush"),
            "CAUTION" => ("Caution", "\uE814", "DangerBrush", "DangerSoftBrush"),
            _ => ("Note", "\uE946", "AccentBrush", "SubtleBgBrush"),
        };

        var section = new Section
        {
            Margin = new Thickness(0, 6, 0, 14),
            Padding = new Thickness(14, 10, 14, 10),
            BorderThickness = new Thickness(4, 0, 0, 0),
        };
        section.SetResourceReference(Section.BackgroundProperty, back);
        section.SetResourceReference(Section.BorderBrushProperty, fore);

        var title = new Paragraph { Margin = new Thickness(0, 0, 0, 4), FontWeight = FontWeights.SemiBold };
        var iconRun = new Run(icon + "  ") { FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 13 };
        iconRun.SetResourceReference(TextElement.ForegroundProperty, fore);
        var labelRun = new Run(label);
        labelRun.SetResourceReference(TextElement.ForegroundProperty, fore);
        title.Inlines.Add(iconRun);
        title.Inlines.Add(labelRun);
        section.Blocks.Add(title);

        var text = new Paragraph { Margin = new Thickness(0) };
        AddInlines(text.Inlines, string.Join(" ", body), ctx);
        section.Blocks.Add(text);
        return section;
    }

    // Inlines

    /// <summary>Per-render state: search highlight and link navigation</summary>
    private sealed class Context(string? highlight, Action<string> navigate)
    {
        public string? Highlight { get; } = string.IsNullOrWhiteSpace(highlight) ? null : highlight.Trim();
        public Action<string> Navigate { get; } = navigate;
        public int Matches { get; set; }
    }

    private static void AddInlines(InlineCollection target, string text, Context ctx)
    {
        int pos = 0;
        foreach (Match m in InlineRegex().Matches(text))
        {
            if (m.Index > pos) AddText(target, text[pos..m.Index], ctx);
            if (m.Groups["b"].Success)
            {
                var bold = new Bold();
                AddText(bold.Inlines, m.Groups["b"].Value, ctx);
                target.Add(bold);
            }
            else if (m.Groups["c"].Success)
            {
                var code = new Span { FontFamily = new FontFamily("Cascadia Mono, Consolas"), FontSize = 13 };
                code.SetResourceReference(TextElement.BackgroundProperty, "SubtleBgBrush");
                AddText(code.Inlines, "\u2009" + m.Groups["c"].Value + "\u2009", ctx);
                target.Add(code);
            }
            else if (m.Groups["lt"].Success || m.Groups["url"].Success)
            {
                string label = m.Groups["lt"].Success ? m.Groups["lt"].Value : m.Groups["url"].Value;
                string url = m.Groups["lu"].Success ? m.Groups["lu"].Value : m.Groups["url"].Value;
                var link = new Hyperlink { TextDecorations = null, Cursor = System.Windows.Input.Cursors.Hand };
                link.SetResourceReference(TextElement.ForegroundProperty, "AccentBrush");
                link.ToolTip = url.StartsWith("topic:", StringComparison.Ordinal) ? null : url;
                AddText(link.Inlines, label, ctx);
                link.Click += (_, _) => ctx.Navigate(url);
                link.MouseEnter += (_, _) => link.TextDecorations = TextDecorations.Underline;
                link.MouseLeave += (_, _) => link.TextDecorations = null;
                target.Add(link);
            }
            else if (m.Groups["i"].Success)
            {
                var italic = new Italic();
                AddText(italic.Inlines, m.Groups["i"].Value, ctx);
                target.Add(italic);
            }
            pos = m.Index + m.Length;
        }
        if (pos < text.Length) AddText(target, text[pos..], ctx);
    }

    /// <summary>Adds plain text, wrapping every occurrence of the search term in a highlighted run</summary>
    private static void AddText(InlineCollection target, string text, Context ctx)
    {
        if (ctx.Highlight is null || text.Length == 0) { target.Add(new Run(text)); return; }

        // diacritics-insensitive search on a folded copy; character positions match one to one for Latin text
        string folded = RemoveDiacritics(text);
        string needle = RemoveDiacritics(ctx.Highlight);
        if (folded.Length != text.Length) { target.Add(new Run(text)); return; }

        int pos = 0;
        while (true)
        {
            int idx = folded.IndexOf(needle, pos, StringComparison.OrdinalIgnoreCase);
            if (idx < 0) break;
            if (idx > pos) target.Add(new Run(text[pos..idx]));
            var hit = new Run(text.Substring(idx, needle.Length));
            hit.SetResourceReference(TextElement.BackgroundProperty, "WarningSoftBrush");
            target.Add(hit);
            ctx.Matches++;
            pos = idx + needle.Length;
        }
        if (pos < text.Length) target.Add(new Run(text[pos..]));
    }
}
