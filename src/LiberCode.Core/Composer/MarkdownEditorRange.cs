using System.Globalization;

namespace LiberCode.Core.Composer;

/// <summary>A text editor range expanded to whole graphemes and line endings.</summary>
internal readonly record struct MarkdownEditorRange(int Start, int End, string NewLine)
{
    public static MarkdownEditorRange Create(string text, int anchor, int active, string defaultNewLine)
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

        return new(start, end, FindLineEnding(text, start, defaultNewLine));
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
