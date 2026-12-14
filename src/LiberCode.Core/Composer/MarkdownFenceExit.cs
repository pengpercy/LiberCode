using LiberCode.Core.Orchestration;

namespace LiberCode.Core.Composer;

/// <summary>A literal draft edit for leaving a top-level code fence.</summary>
public readonly record struct MarkdownFenceExit(int Start, int End, string Replacement)
{
    /// <summary>Only a whole, newly typed top-level closing line can open prose.</summary>
    public static MarkdownFenceExit? AtTypedCloser(string text, int start, int caret)
    {
        if (text.Length > ComposerSubmissionValidator.ProviderTurnLimit || start <= 0 || start >= text.Length ||
            caret > text.Length || caret < start + 3 || text[start - 1] is not ('\r' or '\n') ||
            caret < text.Length && text[caret] is not ('\r' or '\n')) return null;
        var line = text.AsSpan(start, caret - start);
        if (line[0] is not ('`' or '~') || line.ContainsAnyExcept(line[0])) return null;

        TranscriptMarkdown.CodeFence? open = null;
        for (var row = 0; row < start;)
        {
            var (end, next) = ReadLine(text, row);
            if (next > start) return null;
            var prior = text.AsSpan(row, end - row);
            if (open is not { } fence) open = TranscriptMarkdown.ReadFence(prior);
            else if (TranscriptMarkdown.IsClosingFence(prior, fence)) open = null;
            row = next;
        }
        if (open is not { Indent: 0 } active || !TranscriptMarkdown.IsClosingFence(line, active)) return null;
        var breakAt = start >= 2 && text[start - 2] == '\r' && text[start - 1] == '\n' ? start - 2 : start - 1;
        return new(caret, caret, text[breakAt..start]);
    }

    public static MarkdownFenceExit? AtFirstBodyLine(string text, int caret)
    {
        if (caret <= 0 || caret >= text.Length || text[caret - 1] is not ('\r' or '\n') ||
            text[caret] == '\n' && text[caret - 1] == '\r') return null;

        TranscriptMarkdown.CodeFence? open = null;
        var openedAt = 0;
        var body = 0;
        for (var lineStart = 0; lineStart < caret;)
        {
            var (lineEnd, next) = ReadLine(text, lineStart);
            if (next > caret) return null;
            var line = text.AsSpan(lineStart, lineEnd - lineStart);
            if (open is { } active)
            {
                if (TranscriptMarkdown.IsClosingFence(line, active))
                    open = null;
            }
            else if (TranscriptMarkdown.ReadFence(line) is { } fence)
            {
                open = fence;
                openedAt = lineStart;
                body = next;
            }
            lineStart = next;
        }
        if (open is not { Indent: 0 } current || body != caret) return null;

        for (var lineStart = body; lineStart < text.Length;)
        {
            var (lineEnd, next) = ReadLine(text, lineStart);
            if (TranscriptMarkdown.IsClosingFence(text.AsSpan(lineStart, lineEnd - lineStart), current))
            {
                if (lineStart == body) return null; // An empty fence has no first code line.
                var bodyEnd = lineStart;
                if (next == lineEnd)
                {
                    // Without anything after the closer, the final body line
                    // is a regular last line, not a blank line from the fence.
                    if (text[bodyEnd - 1] == '\n') bodyEnd--;
                    if (bodyEnd > body && text[bodyEnd - 1] == '\r') bodyEnd--;
                }
                return new(openedAt, next, text[body..bodyEnd]);
            }
            lineStart = next;
        }
        return null;
    }

    /// <summary>Plain Enter at the end of two blank lines in a top-level fenced draft.</summary>
    public static MarkdownFenceExit? AtTrailingBlankLines(string text, int caret)
    {
        const int limit = ComposerSubmissionValidator.ProviderTurnLimit;
        if (text.Length > limit || caret < 2 || caret > text.Length ||
            caret < text.Length && (text[caret] is not ('\r' or '\n') ||
                text[caret] == '\n' && text[caret - 1] == '\r')) return null;

        // Match two line breaks including their horizontal indentation, never a split CRLF.
        var start = caret;
        for (var i = 0; i < 2; i++)
        {
            while (start > 0 && text[start - 1] is ' ' or '\t') start--;
            if (start == 0 || text[start - 1] is not ('\r' or '\n')) return null;
            if (text[--start] == '\n' && start > 0 && text[start - 1] == '\r') start--;
        }

        TranscriptMarkdown.CodeFence? open = null;
        for (var row = 0; row < start;)
        {
            var (end, next) = ReadLine(text, row);
            var line = text.AsSpan(row, end - row);
            if (open is { } active)
            {
                if (TranscriptMarkdown.IsClosingFence(line, active)) open = null;
            }
            else if (end < start) // The opener's own line break is not a blank body line.
                open = TranscriptMarkdown.ReadFence(line);
            row = next;
        }
        if (open is not { Indent: 0 } fence) return null;

        // Only the end of the draft or a real, immediately adjacent closer ends the code.
        // Preserve an existing closer byte-for-byte and leave subsequent prose untouched.
        var newLine = text[start..ReadLine(text, start).Next];
        var through = caret;
        string closing;
        if (caret == text.Length)
            closing = newLine + new string(fence.Marker, fence.Count);
        else
        {
            var closeStart = ReadLine(text, caret).Next;
            through = ReadLine(text, closeStart).End;
            if (!TranscriptMarkdown.IsClosingFence(text.AsSpan(closeStart, through - closeStart), fence))
                return null;
            closing = text[caret..through];
        }
        var replacement = closing + newLine;
        return text.Length - (through - start) + replacement.Length <= limit
            ? new MarkdownFenceExit(start, through, replacement)
            : null;
    }

    private static (int End, int Next) ReadLine(string text, int start)
    {
        var end = start;
        while (end < text.Length && text[end] is not ('\r' or '\n')) end++;
        if (end == text.Length) return (end, end);
        return (end, text[end] == '\r' && end + 1 < text.Length && text[end + 1] == '\n' ? end + 2 : end + 1);
    }
}
