using System.Text;

namespace LiberCode.Core.Composer;

/// <summary>Plans a literal Markdown block quotation without consuming neighboring draft text.</summary>
public readonly record struct MarkdownQuoteEdit(int Start, int End, string Replacement, int ContentEnd)
{
    public static MarkdownQuoteEdit Create(string text, int anchor, int active, string defaultNewLine)
    {
        var (start, end, eol) = MarkdownEditorRange.Create(text, anchor, active, defaultNewLine);
        var output = new StringBuilder();
        if (start > 0 && !IsLineBreak(text[start - 1])) output.Append(eol);
        output.Append("> ");
        for (var i = start; i < end; i++)
        {
            var c = text[i];
            output.Append(c);
            if (!IsLineBreak(c)) continue;
            if (c == '\r' && i + 1 < end && text[i + 1] == '\n') output.Append(text[++i]);
            if (i + 1 < end) output.Append("> ");
        }

        var contentEnd = start + output.Length;
        if (end < text.Length)
        {
            // Markdown permits lazy blockquote continuations. Ensure a blank
            // separator before the existing suffix without consuming its bytes.
            var breaks = IsLineBreak(output[^1]) ? 1 : 0;
            for (var i = end; breaks < 2 && i < text.Length && IsLineBreak(text[i]); i++)
            {
                if (text[i] == '\r' && i + 1 < text.Length && text[i + 1] == '\n') i++;
                breaks++;
            }
            for (; breaks < 2; breaks++) output.Append(eol);
        }
        return new(start, end, output.ToString(), contentEnd);
    }

    private static bool IsLineBreak(char c) => c is '\r' or '\n';
}
