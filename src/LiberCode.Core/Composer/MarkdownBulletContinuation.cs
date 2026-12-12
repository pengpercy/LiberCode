namespace LiberCode.Core.Composer;

/// <summary>Continues a non-empty Markdown bullet at a literal editor insertion point.</summary>
public static class MarkdownBulletContinuation
{
    public static string? NewLine(string text, int caret, string defaultNewLine)
    {
        if (caret <= 0 || caret > text.Length ||
            caret < text.Length && text[caret - 1] == '\r' && text[caret] == '\n' ||
            MarkdownCodeIndentation.IsLiteralCodeLine(text, caret))
            return null;

        var start = caret;
        while (start > 0 && text[start - 1] is not ('\r' or '\n')) start--;
        var prefix = text.AsSpan(start, caret - start);
        var marker = 0;
        while (marker < prefix.Length && prefix[marker] is ' ' or '\t') marker++;
        if (marker + 2 >= prefix.Length || prefix[marker] is not ('-' or '*' or '+') ||
            prefix[marker + 1] is not (' ' or '\t'))
            return null;
        var body = prefix[(marker + 1)..].TrimStart();
        if (body.IsEmpty) return null;

        var bullet = prefix[marker];
        if (bullet is '-' or '*' && IsThematicBreak())
            return null;
        var task = body.Length >= 3 && body[0] == '[' && body[1] is ' ' or 'x' or 'X' && body[2] == ']' &&
            (body.Length == 3 || char.IsWhiteSpace(body[3]));
        if (task && body[3..].Trim().IsEmpty) return null;
        var range = MarkdownEditorRange.Create(text, caret, caret, defaultNewLine);
        if (range.Start != caret || range.End != caret) return null;
        return range.NewLine + prefix[..marker].ToString() + bullet + (task ? " [ ] " : " ");

        bool IsThematicBreak()
        {
            var count = 0;
            for (var at = start + marker; at < text.Length && text[at] is not ('\r' or '\n'); at++)
            {
                var ch = text[at];
                if (ch == bullet) count++;
                else if (ch is not (' ' or '\t')) return false;
            }
            return count >= 3;
        }
    }
}
