using System.Text;

namespace LiberCode.Core.Orchestration;

public static partial class TranscriptMarkdown
{
    public readonly record struct InlineLink(string Label, string Destination, int End);

    public static bool TryReadInlineLink(string text, int start, out InlineLink link)
    {
        link = default;
        if ((uint)start >= (uint)text.Length || text[start] != '[' || IsEscaped(text, start)) return false;
        const int tokenLimit = 8192;
        var boundary = start + Math.Min(text.Length - start, tokenLimit);
        var cursor = start + 1;
        var bracketDepth = 0;
        int labelEnd;
        for (; cursor < boundary; cursor++)
        {
            if (text[cursor] == '\\' && cursor + 1 < boundary) { cursor++; continue; }
            if (text[cursor] == '[' && ++bracketDepth > 64) return false;
            if (text[cursor] == ']' && --bracketDepth < 0) break;
        }
        if (cursor + 1 >= boundary || text[cursor + 1] != '(') return false;
        labelEnd = cursor;
        cursor += 2;
        if (!EatLinkSpacing(text, ref cursor, boundary) || cursor >= boundary) return false;

        string destination;
        if (text[cursor] == '<')
        {
            var destStart = ++cursor;
            while (cursor < boundary && text[cursor] is not ('>' or '\n' or '\r' or '<')) cursor++;
            if (cursor >= boundary || text[cursor] != '>') return false;
            destination = text[destStart..cursor++];
        }
        else
        {
            var destStart = cursor;
            var parentheses = 0;
            for (; cursor < boundary; cursor++)
            {
                var current = text[cursor];
                if (current == '\\' && cursor + 1 < boundary && text[cursor + 1] is '(' or ')') { cursor++; continue; }
                if (current is ' ' or '\t' or '\r' or '\n') break;
                if (current == '(' && ++parentheses > 64) return false;
                if (current == ')' && --parentheses < 0) break;
            }
            if (parentheses > 0) return false;
            destination = text[destStart..cursor];
        }
        if (!EatLinkSpacing(text, ref cursor, boundary) || cursor >= boundary || text[cursor] != ')') return false;
        link = new(text[(start + 1)..labelEnd], destination, cursor + 1);
        return true;
    }

    public static IEnumerable<string> InlineCodeSpans(string markdown)
    {
        foreach (var block in LinkTextBlocks(markdown))
            for (var cursor = 0; cursor < block.Length;)
                if (TryReadInlineCode(block, cursor, out var code, out var codeEnd))
                {
                    yield return code;
                    cursor = codeEnd;
                }
                else cursor++;
    }

    public static IEnumerable<string> LinkDestinations(string markdown)
    {
        foreach (var block in LinkTextBlocks(markdown))
            for (var cursor = 0; cursor < block.Length;)
                if (TryReadInlineCode(block, cursor, out _, out var codeEnd)) cursor = codeEnd;
                else if (TryReadInlineLink(block, cursor, out var link))
                {
                    yield return link.Destination;
                    cursor = link.End;
                }
                else cursor++;
    }

    private static IEnumerable<string> LinkTextBlocks(string markdown)
    {
        var lines = SplitLines(MaskMarkdownFrontmatter(markdown));
        var block = new StringBuilder();
        for (var index = 0; index < lines.Length; index++)
        {
            var line = lines[index];
            var theme = line.Trim();
            var footnote = theme.StartsWith("[^", StringComparison.Ordinal) && theme.IndexOf("]:", StringComparison.Ordinal) > 0;
            if (ReadFence(line) is { } fence)
            {
                if (block.Length != 0) { yield return block.ToString(); block.Clear(); }
                while (++index < lines.Length && !IsClosingFence(lines[index], fence)) { }
                continue;
            }
            var separator = theme.Length >= 3 && theme[0] is '*' or '-' or '_' &&
                theme.Count(ch => ch == theme[0]) >= 3 && theme.All(ch => ch == theme[0] || ch is ' ' or '\t');
            if (theme.Length == 0 || footnote || separator || ListMarker(line) is not null)
            {
                if (block.Length != 0) { yield return block.ToString(); block.Clear(); }
                if (theme.Length == 0 || footnote || separator) continue;
            }
            if (block.Length > 0) block.Append('\n');
            block.Append(line);
        }
        if (block.Length != 0) yield return block.ToString();
    }

    private static bool EatLinkSpacing(string value, ref int cursor, int boundary)
    {
        var lineBreak = false;
        while (cursor < boundary)
        {
            if (value[cursor] is ' ' or '\t') { cursor++; continue; }
            if (value[cursor] is not ('\r' or '\n')) break;
            if (lineBreak) return false;
            lineBreak = true;
            if (value[cursor++] == '\r' && cursor < boundary && value[cursor] == '\n') cursor++;
        }
        return true;
    }

    private static bool IsEscaped(string text, int start)
    {
        var escapes = 0;
        while (start > 0 && text[--start] == '\\') escapes++;
        return escapes % 2 != 0;
    }
}
