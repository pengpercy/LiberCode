namespace LiberCode.Core.Composer;

/// <summary>Preserves the current literal code indentation without treating prose as code.</summary>
public static class MarkdownCodeIndentation
{
    public static string? NewLine(string text, int caret, string fallbackNewLine)
    {
        if ((uint)caret > (uint)text.Length) return null;
        var lineStart = 0;
        var fence = '\0';
        var fenceLength = 0;
        while (lineStart <= text.Length)
        {
            var tail = text.AsSpan(lineStart);
            var boundary = tail.IndexOfAny('\r', '\n');
            var line = boundary >= 0 ? tail[..boundary] : tail;
            var next = lineStart + line.Length;
            if (next < text.Length)
            {
                var end = next + (text[next] == '\r' && next + 1 < text.Length && text[next + 1] == '\n' ? 2 : 1);
                if (caret == next + 1 && end - next == 2) return null;
            }

            var syntax = Fence(line);
            if (caret <= next)
            {
                if (fence == '\0' || Closes(syntax, fence, fenceLength)) return null;
                var beforeCaret = caret - lineStart;
                var indent = 0;
                while (indent < beforeCaret && line[indent] is ' ' or '\t') indent++;
                if (indent == 0) return null;
                var (_, _, newLine) = MarkdownEditorRange.Create(text, caret, caret, fallbackNewLine);
                return newLine + line[..indent].ToString();
            }

            if (fence == '\0')
            {
                if (syntax.Count >= 3 && syntax.CanOpen)
                    (fence, fenceLength) = (syntax.Marker, syntax.Count);
            }
            else if (Closes(syntax, fence, fenceLength)) (fence, fenceLength) = ('\0', 0);
            if (next == text.Length) break;
            lineStart = next + (text[next] == '\r' && next + 1 < text.Length && text[next + 1] == '\n' ? 2 : 1);
        }

        return null;
    }

    private static bool Closes((char Marker, int Count, bool CanOpen, bool IsOnlyFence) syntax, char fence, int length) =>
        syntax.Marker == fence && syntax.Count >= length && syntax.IsOnlyFence;

    private static (char Marker, int Count, bool CanOpen, bool IsOnlyFence) Fence(ReadOnlySpan<char> line)
    {
        var at = 0;
        while (at < line.Length && at < 4 && line[at] == ' ') at++;
        if (at == line.Length || at == 4 || line[at] is not ('`' or '~')) return default;
        var marker = line[at];
        var end = at + 1;
        while (end < line.Length && line[end] == marker) end++;
        if (end - at < 3) return default;
        var tail = line[end..];
        var only = true;
        foreach (var c in tail)
            if (c is not (' ' or '\t')) { only = false; break; }
        return (marker, end - at, marker == '~' || !tail.Contains('`'), only);
    }
}
