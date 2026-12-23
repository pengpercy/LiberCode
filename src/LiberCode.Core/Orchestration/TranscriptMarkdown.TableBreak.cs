namespace LiberCode.Core.Orchestration;

public static partial class TranscriptMarkdown
{
    /// <summary>A literal, attribute-free break in a native table cell; never an HTML element or navigation target.</summary>
    public static bool TryReadTableLineBreak(string text, int start, out int end)
    {
        end = start;
        if ((uint)start >= (uint)text.Length ||
            !text.AsSpan(start).StartsWith("<br", StringComparison.OrdinalIgnoreCase) || IsEscaped(text, start))
            return false;

        // Cells are parsed from one physical Markdown line. Admit only ASCII
        // horizontal whitespace, with the optional self-closing slash directly
        // before '>'. Attributes, closing tags and malformed spellings stay text.
        var cursor = start + 3;
        while (cursor < text.Length && text[cursor] is (' ' or '\t')) cursor++;
        if (cursor < text.Length && text[cursor] == '/') cursor++;
        if (cursor >= text.Length || text[cursor] != '>') return false;
        end = cursor + 1;
        return true;
    }
}
