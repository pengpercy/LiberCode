namespace LiberCode.Core.Orchestration;

/// <summary>Derives a local display title from authored text without interpreting links.</summary>
public static class ThreadTitlePresentation
{
    private const int PrefixLimit = 48;

    public static string FromPrompt(string prompt, string emptyTitle)
    {
        if (prompt.Length == 0) return emptyTitle;
        var newline = prompt.IndexOf('\n');
        var title = (newline < 0 ? prompt : prompt[..newline]).TrimEnd();
        return title.Length > PrefixLimit
            ? ComposerContextPresentation.GraphemePrefix(title, PrefixLimit) + "…"
            : title;
    }
}
