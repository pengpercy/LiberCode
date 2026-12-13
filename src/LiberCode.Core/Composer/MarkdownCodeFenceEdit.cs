namespace LiberCode.Core.Composer;

/// <summary>Plans one literal, undoable Markdown code-fence replacement in UTF-16 editor offsets.</summary>
public readonly record struct MarkdownCodeFenceEdit(
    int Start,
    int End,
    string Replacement,
    int ContentStart,
    int ContentEnd)
{
    public static MarkdownCodeFenceEdit Create(string text, int anchor, int active, string defaultNewLine)
    {
        var selection = MarkdownEditorRange.Create(text, anchor, active, defaultNewLine);
        return Create(text, selection, text.AsSpan(selection.Start, selection.End - selection.Start));
    }

    public static MarkdownCodeFenceEdit CreateForPaste(string text, int anchor, int active, string defaultNewLine,
        string clipboardText) => Create(text, MarkdownEditorRange.Create(text, anchor, active, defaultNewLine), clipboardText);

    private static MarkdownCodeFenceEdit Create(string text, MarkdownEditorRange selection, ReadOnlySpan<char> selected)
    {
        var (start, end, eol) = selection;
        var fence = FenceFor(selected);
        var leading = start > 0 && text[start - 1] is not ('\r' or '\n') ? eol : "";
        var trailing = end < text.Length && text[end] is not ('\r' or '\n') ? eol : "";
        var beforeClosing = selected.Length > 0 && selected[^1] is '\r' or '\n' ? "" : eol;
        var contentStart = start + leading.Length + fence.Length + eol.Length;
        var replacement = leading + fence + eol + selected.ToString() + beforeClosing + fence + trailing;
        return new(start, end, replacement, contentStart, contentStart + selected.Length);
    }

    internal static string FenceFor(ReadOnlySpan<char> selected)
    {
        var longest = 0;
        var run = 0;
        foreach (var character in selected)
        {
            run = character == '`' ? run + 1 : 0;
            longest = Math.Max(run, longest);
        }
        return new string('`', Math.Max(3, longest + 1));
    }
}
