namespace LiberCode.Core.Composer;

/// <summary>Continues a non-empty Markdown bullet at a literal editor insertion point.</summary>
public static class MarkdownBulletContinuation
{
    public static string? NewLine(string text, int caret, string defaultNewLine) =>
        NewLine(text, caret, defaultNewLine, continueTasks: true);

    public static string? NewLine(string text, int caret, string defaultNewLine, bool continueTasks)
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
        var bullet = prefix[marker];
        if (bullet is '-' or '*' && IsThematicBreak())
            return null;

        // A prefix alone cannot distinguish a split inside the checkbox from a
        // split at the start of its text. Inspect only this physical line.
        var body = text.AsSpan(start + marker + 2);
        var boundary = body.IndexOfAny('\r', '\n');
        if (boundary >= 0) body = body[..boundary];
        var lineEnd = start + marker + 2 + body.Length;
        body = body.TrimStart();
        var task = body.Length >= 3 && body[0] == '[' && body[1] is ' ' or 'x' or 'X' && body[2] == ']' &&
            (body.Length == 3 || char.IsWhiteSpace(body[3]));
        if (task)
        {
            var content = body[3..].TrimStart();
            if (!continueTasks || content.IsEmpty || caret < lineEnd - content.Length) return null;
        }
        else if (prefix[(marker + 1)..].TrimStart().IsEmpty) return null;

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
