namespace LiberCode.Core.Composer;

public sealed record MarkdownInlineEmphasisEdit(int Start, int End, string Replacement, int ContentStart, int ContentEnd);

public static class MarkdownInlineEmphasis
{
    public static MarkdownInlineEmphasisEdit? WrapSelection(string text, int anchor, int active)
    {
        if (anchor == active || (uint)anchor > (uint)text.Length || (uint)active > (uint)text.Length) return null;
        var (start, end, _) = MarkdownEditorRange.Create(text, anchor, active, "\n");
        if (end <= start) return null;
        var selection = text.AsSpan(start, end - start);
        if (char.IsWhiteSpace(selection[0]) || char.IsWhiteSpace(selection[^1]) ||
            selection.ContainsAny("\r\n*`") || MarkdownCodeIndentation.IsLiteralCodeLine(text, start))
            return null;
        var lineStart = start;
        while (lineStart > 0 && text[lineStart - 1] is not ('\r' or '\n')) lineStart--;
        var prefix = text.AsSpan(lineStart, start - lineStart);
        if (prefix.StartsWith("    ") || prefix.StartsWith("\t") || prefix.TrimStart().StartsWith(">") || IsWithinCodeSpan(prefix)) return null;
        return new(start, end, "*" + selection.ToString() + "*", start + 1, end + 1);
    }

    private static bool IsWithinCodeSpan(ReadOnlySpan<char> text)
    {
        var opening = 0;
        for (var cursor = 0; cursor < text.Length;)
        {
            if (text[cursor] == '\\' && opening == 0 && cursor + 1 < text.Length)
            {
                cursor += 2; // escaped delimiters outside code are literal
                continue;
            }
            if (text[cursor] != '`') { cursor++; continue; }
            var first = cursor++;
            while (cursor < text.Length && text[cursor] == '`') cursor++;
            var count = cursor - first;
            if (opening == 0) opening = count;
            else if (opening == count) opening = 0;
        }
        return opening != 0;
    }
}
