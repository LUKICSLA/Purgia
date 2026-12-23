using System.Text.RegularExpressions;
using Purgia.Wpf.ViewModels;

namespace Purgia.Wpf.Help;

/// <param name="Mark">"1." for steps in order, otherwise a bullet</param>
public sealed record GuidePoint(string Mark, string Text);

/// <summary>What Purgi says about a page: the first paragraph and the first steps of its help topic, so there is nothing to keep up to date twice</summary>
public sealed record PageGuide(string Title, string Intro, IReadOnlyList<GuidePoint> Points)
{
    private const int MaxPoints = 4, MaxIntro = 260, MaxPoint = 170;

    public static PageGuide For(PageViewModel page)
    {
        var lines = HelpContent.Topics.FirstOrDefault(t => t.Id == page.HelpId)?.Markdown.Split('\n').Select(l => l.TrimEnd()).ToList() ?? [];
        var purpose = page.Purpose is { Length: > 0 } p ? p + "." : "";

        var intro = lines.SkipWhile(l => l.Length == 0 || l.StartsWith('#')).FirstOrDefault() ?? "";
        // "Finds downloads you no longer need:" belongs to the list below it
        intro = intro.Length == 0 || intro.EndsWith(':') || !char.IsLetter(intro.TrimStart('*')[0]) ? purpose : Shorten(Clean(intro), MaxIntro);

        var steps = FirstList(lines, l => Regex.IsMatch(l, @"^\d+\. ")).Where(l => !l.EndsWith(':')).ToList();
        var points = steps.Count > 0 ? steps : FirstList(lines, l => l.StartsWith("- "));
        return new PageGuide(page.Title, intro,
            points.Take(MaxPoints).Select((l, i) => new GuidePoint(steps.Count > 0 ? $"{i + 1}." : "•", Shorten(Clean(Regex.Replace(l, @"^(\d+\.|-) ", "")), MaxPoint))).ToList());
    }

    private static List<string> FirstList(List<string> lines, Func<string, bool> item) => lines.SkipWhile(l => !item(l)).TakeWhile(item).ToList();

    private static string Clean(string markdown) => HelpRenderer.PlainText(markdown).Trim();

    /// <summary>Whole sentences up to the limit, at least one</summary>
    private static string Shorten(string text, int max)
    {
        if (text.Length <= max) return text;
        int end = -1;
        foreach (Match m in Regex.Matches(text, @"[.!?](?= [A-Z])"))
            if (end < 0 || m.Index < max) end = m.Index + 1;
        if (end > 0 && end <= max * 3 / 2) return text[..end];
        int space = text.LastIndexOf(' ', max);
        return text[..(space > 0 ? space : max)].TrimEnd(',', ';', ' ', '–') + "…";
    }
}
