namespace Purgia.Wpf.Help;

/// <summary>One help topic: id (for links and F1 context), title, Segoe icon and Markdown text</summary>
/// <remarks>
/// Page topics use the page's <see cref="ViewModels.PageViewModel.HelpId"/> as id, so F1 opens them.
/// Markdown subset: # ## ### headings, paragraphs, "- " and "1. " lists, | tables |, &gt; [!TIP] / [!NOTE] / [!IMPORTANT] /
/// [!WARNING] / [!CAUTION] callouts, **bold**, *italic*, `code`, [links](topic:id#heading) and https:// links.
/// </remarks>
internal sealed record HelpTopic(string Id, string Title, string Icon, string Markdown);

/// <summary>The built-in user guide (Help window, F1)</summary>
internal static partial class HelpContent
{
    public static readonly IReadOnlyList<HelpTopic> Topics =
    [
        .. BasicsTopics, .. CleaningTopics, .. SystemTopics, .. ProgramsTopics, .. FilesTopics, .. RecoveryTopics, .. DisksTopics, .. PurgiaTopics,
    ];

    /// <summary>The topic with this id, or the first topic</summary>
    public static HelpTopic Get(string id) => Topics.FirstOrDefault(t => t.Id == id) ?? Topics[0];
}
