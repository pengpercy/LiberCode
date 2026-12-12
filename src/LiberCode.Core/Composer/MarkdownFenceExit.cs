using LiberCode.Core.Orchestration;

namespace LiberCode.Core.Composer;

/// <summary>A literal draft edit for Backspace at the first line of a closed top-level fence.</summary>
public readonly record struct MarkdownFenceExit(int Start, int End, string Replacement)
{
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

    private static (int End, int Next) ReadLine(string text, int start)
    {
        var end = start;
        while (end < text.Length && text[end] is not ('\r' or '\n')) end++;
        if (end == text.Length) return (end, end);
        return (end, text[end] == '\r' && end + 1 < text.Length && text[end + 1] == '\n' ? end + 2 : end + 1);
    }
}
