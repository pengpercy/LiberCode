namespace LiberCode.Core.Composer;

public sealed record MarkdownOrderedIndentEdit(int Start, int End, string Replacement, int Caret);

/// <summary>Moves an ordinary numbered sibling under a preceding numbered parent.</summary>
public static class MarkdownOrderedListIndent
{
    public static MarkdownOrderedIndentEdit? NestFirstChild(string text, int caret)
    {
        if (caret <= 0 || caret > text.Length ||
            caret < text.Length && text[caret - 1] == '\r' && text[caret] == '\n' ||
            MarkdownCodeIndentation.IsLiteralCodeLine(text, caret))
            return null;

        var start = LineStart(text, caret);
        var end = LineEnd(text, caret);
        if (start <= 0 || Parse(text.AsSpan(start, end - start)) is not { } item ||
            item.Indent > 3 || caret < start + item.Content)
            return null;

        var previousEnd = start - 1;
        if (previousEnd > 0 && text[previousEnd] == '\n' && text[previousEnd - 1] == '\r') previousEnd--;
        var previousStart = LineStart(text, previousEnd);
        var previousLine = text.AsSpan(previousStart, previousEnd - previousStart);
        if (Parse(previousLine) is not { } parent || parent.Indent != item.Indent || parent.Delimiter != item.Delimiter ||
            MarkdownCodeIndentation.IsLiteralCodeLine(text, previousStart))
            return null;

        // This command handles a first child at the tail of a sibling run. Do
        // not break an existing descendant hierarchy or renumber other items.
        if (end < text.Length)
        {
            var nextStart = end + (text[end] == '\r' && end + 1 < text.Length && text[end + 1] == '\n' ? 2 : 1);
            var following = text.AsSpan(nextStart, LineEnd(text, nextStart) - nextStart);
            if (!following.Trim().IsEmpty &&
                (Columns(following[..IndentLength(following)], 0) > item.Indent ||
                    Parse(following) is { } sibling && sibling.Indent == item.Indent))
                return null;
        }
        var replacedEnd = start + item.IndentLength + item.NumberLength;
        var replacement = previousLine[..parent.IndentLength].ToString() + new string(' ', parent.ContentColumn - parent.Indent) + "1";
        return new(start, replacedEnd, replacement, caret - (replacedEnd - start) + replacement.Length);
    }

    private static int LineStart(string value, int at)
    {
        while (at > 0 && value[at - 1] is not ('\n' or '\r')) at--;
        return at;
    }

    private static int LineEnd(string value, int at)
    {
        while (at < value.Length && value[at] is not ('\n' or '\r')) at++;
        return at;
    }

    private sealed record Marker(int IndentLength, int Indent, int NumberLength, char Delimiter, int Content, int ContentColumn);

    private static Marker? Parse(ReadOnlySpan<char> line)
    {
        var start = IndentLength(line);
        var at = start;
        while (at < line.Length && char.IsAsciiDigit(line[at])) at++;
        var digits = at - start;
        if (digits is < 1 or > 9 || at + 1 >= line.Length || line[at] is not ('.' or ')') ||
            line[at + 1] is not (' ' or '\t')) return null;
        var delimiter = line[at++];
        var padding = at;
        while (at < line.Length && line[at] is ' ' or '\t') at++;
        if (at >= line.Length || line[at..].Trim().IsEmpty) return null;
        var indent = Columns(line[..start], 0);
        var markerEnd = indent + digits + 1;
        var pad = Columns(line[padding..at], markerEnd) - markerEnd;
        return new(start, indent, digits, delimiter, at, markerEnd + (pad is >= 1 and <= 4 ? pad : 1));
    }

    private static int IndentLength(ReadOnlySpan<char> line)
    {
        var count = 0;
        while (count < line.Length && line[count] is ' ' or '\t') count++;
        return count;
    }

    private static int Columns(ReadOnlySpan<char> whitespace, int column)
    {
        foreach (var ch in whitespace) column += ch == '\t' ? 4 - column % 4 : 1;
        return column;
    }
}
