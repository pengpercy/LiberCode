using LiberCode.Core.Orchestration;

namespace LiberCode.Core.Composer;

public sealed record MarkdownInlineEmphasisEdit(int Start, int End, string Replacement, int ContentStart, int ContentEnd);

public static class MarkdownInlineEmphasis
{
    public static MarkdownInlineEmphasisEdit? WrapSelection(string text, int anchor, int active) =>
        Wrap(text, anchor, active, '*');

    // Only handle an explicitly typed delimiter over a real selection. The
    // collapsed Mod+I typing run has its own incremental boundary rules.
    public static MarkdownInlineEmphasisEdit? WrapTypedSelection(string text, int anchor, int active, char marker)
    {
        if (marker is not ('*' or '`') || text.Length > ComposerSubmissionValidator.ProviderTurnLimit - 2 ||
            Wrap(text, anchor, active, marker) is not { } edit) return null;
        var start = edit.Start;
        var end = edit.End;
        if (TouchesReference(text, start, end)) return null;

        // Read the result in context, not just the replacement. Adjacent
        // backticks may join into a wider delimiter, or a backslash may escape it.
        var result = string.Concat(text.AsSpan(0, start), edit.Replacement, text.AsSpan(end));
        return ReadMark(result, start) is { } span && span.End == end + 2 &&
            span.Content.AsSpan().SequenceEqual(text.AsSpan(start, end - start)) ? edit : null;
    }

    internal static (char Marker, string Content, int End)? ReadMark(string text, int start)
    {
        if ((uint)start >= (uint)text.Length || text[start] is not ('*' or '`') ||
            start > 0 && text[start - 1] is '`' or '*' or '\\') return null;
        var marker = text[start];
        var body = start + 1;
        var close = text.IndexOf(marker, body);
        if (close <= body || char.IsWhiteSpace(text[body]) || char.IsWhiteSpace(text[close - 1]) ||
            text.AsSpan(body, close - body).ContainsAny('\r', '\n') ||
            close + 1 < text.Length && text[close + 1] == marker) return null;
        if (marker == '*')
            return text[close - 1] == '\\' ? null : (marker, text[body..close], close + 1);
        return TranscriptMarkdown.TryReadInlineCode(text, start, out var code, out var end) && end == close + 1
            ? (marker, code, end) : null;
    }

    private static bool TouchesReference(string text, int start, int end)
    {
        var lineStart = start;
        while (lineStart > 0 && text[lineStart - 1] is not ('\r' or '\n')) lineStart--;
        var lineEnd = end;
        while (lineEnd < text.Length && text[lineEnd] is not ('\r' or '\n')) lineEnd++;
        var line = text.AsSpan(lineStart, lineEnd - lineStart);
        if (!line.ContainsAny("[@$")) return false;
        // Never wrap part of a serialized path, including a quoted @ path
        // with spaces. Do not resolve, stat or rewrite its destination.
        if (line.Length >= 32_768) return true;
        return ComposerInlineTokens.Collect(line.ToString() + " ").Any(token =>
            lineStart + token.Start < end && lineStart + token.End > start);
    }

    private static MarkdownInlineEmphasisEdit? Wrap(string text, int anchor, int active, char marker)
    {
        if (anchor == active || (uint)anchor > (uint)text.Length || (uint)active > (uint)text.Length) return null;
        var (start, end, _) = MarkdownEditorRange.Create(text, anchor, active, "\n");
        if (end <= start) return null;
        var selection = text.AsSpan(start, end - start);
        if (char.IsWhiteSpace(selection[0]) || char.IsWhiteSpace(selection[^1]) ||
            selection.ContainsAny("\r\n`") || marker == '*' && selection.Contains('*') || MarkdownCodeIndentation.IsLiteralCodeLine(text, start))
            return null;
        var lineStart = start;
        while (lineStart > 0 && text[lineStart - 1] is not ('\r' or '\n')) lineStart--;
        var prefix = text.AsSpan(lineStart, start - lineStart);
        if (prefix.StartsWith("    ") || prefix.StartsWith("\t") || prefix.TrimStart().StartsWith(">") || IsWithinCodeSpan(prefix)) return null;
        return new(start, end, marker + selection.ToString() + marker, start + 1, end + 1);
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
