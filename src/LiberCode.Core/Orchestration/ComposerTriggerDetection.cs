using System.Globalization;
using System.Text;

namespace LiberCode.Core.Orchestration;

/// <summary>Lexical composer suggestions; recognition never authorizes a file, network lookup, skill or command.</summary>
public readonly record struct ComposerTrigger(char Prefix, string Query, int Start, int End);

public static class ComposerTriggerDetection
{
    public static ComposerTrigger? Detect(string text, int cursor)
    {
        cursor = Math.Clamp(cursor, 0, text.Length);
        var start = cursor;
        while (start > 0 && !IsWhitespace(text[start - 1])) start--;
        if (start == cursor) return null;
        var token = text.AsSpan(start, cursor - start);
        if (token[0] == '/')
        {
            var end = cursor;
            while (end < text.Length && !IsWhitespace(text[end])) end++;
            return text.AsSpan(start + 1, end - start - 1).IndexOfAny('/', '\\') >= 0
                ? null : new('/', token[1..].ToString(), start, cursor);
        }

        if (token[0] == '@')
        {
            // Preserve native quote/address handling; no tokenization or path
            // expansion for pasted quoted values or an email-like suffix.
            var query = token[1..];
            return query.Contains('@') || query.StartsWith("\"")
                ? null : new('@', query.ToString(), start, cursor);
        }

        if (Rune.DecodeFromUtf16(token, out var first, out var width) == System.Buffers.OperationStatus.Done &&
            Rune.GetUnicodeCategory(first) == UnicodeCategory.CurrencySymbol)
        {
            var query = token[width..].ToString();
            return ComposerInlineTokens.IsMoney(query) ? null : new('$', query, start, cursor);
        }

        var pound = token.LastIndexOf('#');
        if (pound < 0 || pound > 0 &&
            CharUnicodeInfo.GetUnicodeCategory(text, start + PreviousScalar(token, pound)) != UnicodeCategory.OpenPunctuation)
            return null;
        // Never replace only the left half of an existing PR reference.
        // Native prose completions still permit closing punctuation after it.
        if (cursor < text.Length && (text[cursor] == '#' ||
            Rune.DecodeFromUtf16(text.AsSpan(cursor), out var next, out _) == System.Buffers.OperationStatus.Done &&
            IsPullRequestQueryRune(next, leading: false)))
            return null;
        var pr = token[(pound + 1)..];
        var leading = true;
        foreach (var rune in pr.EnumerateRunes())
        {
            if (!IsPullRequestQueryRune(rune, leading)) return null;
            leading = false;
        }
        return new('#', pr.ToString(), start + pound, cursor);
    }

    private static bool IsPullRequestQueryRune(Rune rune, bool leading)
    {
        var category = Rune.GetUnicodeCategory(rune);
        return Rune.IsLetter(rune) || category is UnicodeCategory.DecimalDigitNumber or UnicodeCategory.LetterNumber or UnicodeCategory.OtherNumber ||
            !leading && (category is UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark or UnicodeCategory.EnclosingMark ||
                rune.Value is '_' or '-');
    }

    public static bool TryParseSideChat(string text, out string prompt)
    {
        prompt = "";
        var body = TrimWhitespace(text.AsSpan());
        if (body.Length == 0 || body[0] != '/') return false;
        var end = 1;
        while (end < body.Length && !IsWhitespace(body[end])) end++;
        var name = body[1..end];
        if (!name.Equals("side", StringComparison.OrdinalIgnoreCase) && !name.Equals("btw", StringComparison.OrdinalIgnoreCase))
            return false;
        var start = end;
        while (start < body.Length && body[start] != '\n' && IsWhitespace(body[start])) start++;
        var content = body[start..];
        var nonspace = 0;
        var leadingLine = 0;
        while (nonspace < content.Length && IsWhitespace(content[nonspace]))
        {
            if (content[nonspace] == '\n') leadingLine = nonspace + 1;
            nonspace++;
        }
        var unindented = content[nonspace..];
        var slash = unindented.Length > 1 && unindented[0] == '/' &&
            (char.IsAsciiLetterOrDigit(unindented[1]) || unindented[1] is '_' or ':' or '-');
        prompt = content.Contains('\n') && !slash ? content[leadingLine..].ToString() : unindented.ToString();
        return true;
    }

    private static ReadOnlySpan<char> TrimWhitespace(ReadOnlySpan<char> text)
    {
        var start = 0;
        var end = text.Length;
        while (start < end && IsWhitespace(text[start])) start++;
        while (end > start && IsWhitespace(text[end - 1])) end--;
        return text[start..end];
    }

    private static bool IsWhitespace(char value) => value == '\uFEFF' || value != '\u0085' && char.IsWhiteSpace(value);

    private static int PreviousScalar(ReadOnlySpan<char> text, int position) =>
        position >= 2 && char.IsSurrogatePair(text[position - 2], text[position - 1]) ? position - 2 : position - 1;
}
