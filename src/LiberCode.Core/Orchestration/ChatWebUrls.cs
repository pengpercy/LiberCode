namespace LiberCode.Core.Orchestration;

/// <summary>Recognizes explicit chat web destinations without opening, resolving, or fetching them.</summary>
public static class ChatWebUrls
{
    private const int MaximumUrlLength = AppLinkClassifier.MaximumUrlLength;

    public static bool TryCreate(string text, out Uri uri)
    {
        uri = null!;
        // External-app candidates and browser-internal URLs are deliberately
        // inert; an explicit HTTP(S) prefix plus a host is still required.
        if (!(text.StartsWith("https://", StringComparison.OrdinalIgnoreCase) || text.StartsWith("http://", StringComparison.OrdinalIgnoreCase)) ||
            AppLinkClassifier.Classify(text, out var parsed) != AppLinkKind.BrowserWeb ||
            parsed is null || string.IsNullOrEmpty(parsed.Host))
            return false;
        uri = parsed;
        return true;
    }

    public static bool TryReadBare(string text, int start, out int end, out Uri uri) =>
        TryReadBare(text, start, out end, out uri, out _);

    // Terminal consumers need the raw boundary before trailing punctuation is trimmed.
    internal static bool TryReadBare(string text, int start, out int end, out Uri uri, out int scannedEnd)
    {
        scannedEnd = end = start;
        uri = null!;
        if (start > 0 && !char.IsWhiteSpace(text[start - 1]) && text[start - 1] is not ('(' or '[' or '{' or '<' or '\'' or '"' or '：' or '（' or '【' or '《' or '“' or '‘' or '「' or '『' or '，' or '、' or '；'))
            return false;
        var tail = text.AsSpan(start);
        if (!tail.StartsWith("https://", StringComparison.OrdinalIgnoreCase) && !tail.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
            return false;
        var parentheses = 0;
        var brackets = 0;
        for (end = start; end < text.Length; end++)
        {
            var ch = text[end];
            if (char.IsWhiteSpace(ch) || char.IsControl(ch) || ch is '<' or '>' or '"' or '\'' or '`' or '}' or '，' or '。' or '；' or '！' or '？' or '）' or '】' or '》' or '”' or '’' or '」' or '』' or '、') break;
            if (ch == '(') parentheses++;
            else if (ch == ')' && parentheses-- <= 0) break;
            if (ch == '[') brackets++;
            else if (ch == ']' && brackets-- <= 0) break;
            if (end - start >= MaximumUrlLength) return false;
        }
        scannedEnd = end;
        while (end > start && text[end - 1] is '.' or ',' or '?' or '!' or ';' or ':') end--;
        return end > start && TryCreate(text[start..end], out uri);
    }

    // Raw tags stay text, including their attributes. <https://...> is an
    // ordinary Markdown autolink shape, not an HTML element.
    public static int EndOfInertTag(string text, int start)
    {
        if (text[start] != '<' || start + 1 >= text.Length ||
            !(char.IsAsciiLetter(text[start + 1]) || text[start + 1] is '/' or '!' or '?') ||
            text.AsSpan(start + 1).StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
            text.AsSpan(start + 1).StartsWith("http://", StringComparison.OrdinalIgnoreCase))
            return start;
        var quote = '\0';
        for (var end = start + 1; end < text.Length && end - start <= MaximumUrlLength; end++)
        {
            var ch = text[end];
            if (quote != '\0')
            {
                if (ch == quote) quote = '\0';
            }
            else if (ch is '\'' or '"') quote = ch;
            else if (ch == '>') return end + 1;
            else if (ch == '<') break;
        }
        return start;
    }
}
