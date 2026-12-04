using System.Globalization;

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
        var start = Math.Clamp(Math.Min(anchor, active), 0, text.Length);
        var end = Math.Clamp(Math.Max(anchor, active), 0, text.Length);
        // External selections can land inside a composed character or CRLF.
        // Wrapping a selection keeps the entire character; a caret snaps forward.
        if (end < text.Length || start < end)
        {
            for (var elementStart = 0; elementStart < end;)
            {
                var elementEnd = elementStart + StringInfo.GetNextTextElementLength(text.AsSpan(elementStart));
                if (start > elementStart && start < elementEnd)
                    start = start == end ? elementEnd : elementStart;
                if (end > elementStart && end < elementEnd)
                    end = elementEnd;
                elementStart = elementEnd;
            }
        }

        var selected = text.AsSpan(start, end - start);
        var eol = FindLineEnding(text, start, defaultNewLine);
        var longest = 0;
        var run = 0;
        foreach (var character in selected)
        {
            run = character == '`' ? run + 1 : 0;
            longest = Math.Max(run, longest);
        }
        var fence = new string('`', Math.Max(3, longest + 1));
        var leading = start > 0 && text[start - 1] is not ('\r' or '\n') ? eol : "";
        var trailing = end < text.Length && text[end] is not ('\r' or '\n') ? eol : "";
        var beforeClosing = selected.Length > 0 && selected[^1] is '\r' or '\n' ? "" : eol;
        var contentStart = start + leading.Length + fence.Length + eol.Length;
        var replacement = leading + fence + eol + selected.ToString() + beforeClosing + fence + trailing;
        return new(start, end, replacement, contentStart, contentStart + selected.Length);
    }

    private static string FindLineEnding(string text, int start, string fallback)
    {
        // Use the line where the fence begins, rather than changing the local
        // convention solely because an earlier part of the draft uses CRLF.
        for (var i = start; i < text.Length; i++)
            if (text[i] is '\r' or '\n') return ReadLineEnding(text, i);
        for (var i = start - 1; i >= 0; i--)
            if (text[i] is '\r' or '\n') return ReadLineEnding(text, i);
        return fallback;
    }

    private static string ReadLineEnding(string text, int index) =>
        text[index] == '\r' ? index + 1 < text.Length && text[index + 1] == '\n' ? "\r\n" : "\r" :
        index > 0 && text[index - 1] == '\r' ? "\r\n" : "\n";
}
