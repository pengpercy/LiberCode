using LiberCode.Core.Orchestration;

namespace LiberCode.Core.Composer;

/// <summary>Splits one literal, unambiguous top-level bold word without changing the surrounding draft.</summary>
public static class MarkdownBoldLineSplit
{
    private const int MaxDraftLength = 16_384;

    public static MarkdownInlineEmphasisEdit? Create(string text, int anchor, int active, string defaultNewLine) =>
        Create(text, anchor, active, defaultNewLine, bullet: false);

    /// <summary>Continues the exact ordinary top-level hyphen bullet while preserving both bold halves.</summary>
    public static MarkdownInlineEmphasisEdit? CreateBullet(string text, int anchor, int active, string defaultNewLine) =>
        Create(text, anchor, active, defaultNewLine, bullet: true);

    private static MarkdownInlineEmphasisEdit? Create(string text, int anchor, int active, string defaultNewLine, bool bullet)
    {
        if (anchor != active || anchor <= 0 || anchor >= text.Length || text.Length > MaxDraftLength ||
            defaultNewLine is not ("\n" or "\r\n"))
            return null;

        // Admit only one plain paragraph-like line with the single explicit mark.
        // Other physical lines must be plain prose (or empty), not Markdown
        // containers, code, additional marks, references or ambiguous indentation.
        var found = false;
        for (var start = 0; start < text.Length;)
        {
            var end = start;
            while (end < text.Length && text[end] is not ('\r' or '\n')) end++;
            var line = text.AsSpan(start, end - start);
            if (anchor >= start && anchor <= end)
            {
                var prefix = bullet ? 2 : 0;
                if (found || bullet && !line.StartsWith("- ") ||
                    !IsSimpleBoldLine(line[prefix..], anchor - start - prefix)) return null;
                found = true;
            }
            else if (!IsPlainLine(line)) return null;

            if (end == text.Length) break;
            if (text[end] == '\r')
            {
                if (end + 1 >= text.Length || text[end + 1] != '\n') return null;
                end++;
            }
            start = end + 1;
        }

        if (!found) return null;
        var range = MarkdownEditorRange.Create(text, anchor, active, defaultNewLine);
        if (range.Start != anchor || range.End != anchor || range.NewLine is not ("\n" or "\r\n"))
            return null;

        var continuation = range.NewLine;
        if (bullet)
        {
            // Reuse the native ordinary list eligibility rather than inventing
            // a list parser, renumbering rule or formatting authority.
            if (MarkdownBulletContinuation.NewLine(text, anchor, defaultNewLine) != range.NewLine + "- ")
                return null;
            continuation += "- ";
        }
        if ((long)text.Length + 4 + continuation.Length > ComposerSubmissionValidator.ProviderTurnLimit)
            return null;

        var replacement = "**" + continuation + "**";
        var caret = anchor + replacement.Length;
        return new(anchor, anchor, replacement, caret, caret);
    }

    private static bool IsSimpleBoldLine(ReadOnlySpan<char> line, int caret)
    {
        if (!line.StartsWith("**") || caret <= 2) return false;
        var close = 2;
        while (close < line.Length && char.IsAsciiLetterOrDigit(line[close])) close++;
        if (caret >= close || close + 2 > line.Length || !line[close..].StartsWith("**")) return false;

        var suffix = line[(close + 2)..];
        // No adjacent delimiter/word, Markdown punctuation, URL or inline token.
        return suffix.IsEmpty || suffix[0] == ' ' && IsPlainCharacters(suffix);
    }

    private static bool IsPlainLine(ReadOnlySpan<char> line) =>
        line.IsEmpty || char.IsAsciiLetter(line[0]) && IsPlainCharacters(line);

    private static bool IsPlainCharacters(ReadOnlySpan<char> line)
    {
        foreach (var character in line)
            if (!char.IsAsciiLetterOrDigit(character) && character is not (' ' or '.' or ',' or '!' or '?'))
                return false;
        return true;
    }
}
