using System.Globalization;
using System.Text;

namespace LiberCode.Core.Composer;

public sealed record MarkdownOrderedIndentEdit(int Start, int End, string Replacement, int Caret);

/// <summary>Edits ordinary numbered list items in the native Markdown composer.</summary>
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

    /// <summary>Split the current item, updating only subsequent siblings in this list.</summary>
    public static MarkdownOrderedIndentEdit? ContinueAtCaret(string text, int caret, string defaultNewLine)
    {
        const int maxNumber = 999_999_999;
        if (caret <= 0 || caret > text.Length) return null;
        var start = LineStart(text, caret);
        var end = LineEnd(text, caret);
        var line = text.AsSpan(start, end - start);
        if (Parse(line) is not { } item || item.Indent > 3 || caret < start + item.Content ||
            MarkdownCodeIndentation.IsLiteralCodeLine(text, caret))
            return null;

        var body = line[item.Content..];
        var task = body.Length >= 3 && body[0] == '[' && body[1] is 'x' or 'X' or ' ' && body[2] == ']' &&
            (body.Length == 3 || body[3] is ' ' or '\t');
        if (task)
        {
            var content = body[3..].TrimStart();
            if (content.IsEmpty || caret < end - content.Length) return null;
        }

        var range = MarkdownEditorRange.Create(text, caret, caret, defaultNewLine);
        if (range.Start != caret || range.End != caret) return null;
        var number = int.Parse(line.Slice(item.IndentLength, item.NumberLength), CultureInfo.InvariantCulture);
        var next = Math.Min(number + 1, maxNumber).ToString(CultureInfo.InvariantCulture).PadLeft(item.NumberLength, '0');
        var insertion = range.NewLine + line[..item.IndentLength].ToString() + next + item.Delimiter + (task ? " [ ] " : " ");

        // Build one replacement up to the last changed digit. Unmodified text,
        // including the split suffix and the original line endings, is verbatim.
        var replacement = new StringBuilder(insertion);
        var copied = caret;
        var expected = number + 2;
        while (end < text.Length && expected <= maxNumber)
        {
            var at = end + (text[end] == '\r' && end + 1 < text.Length && text[end + 1] == '\n' ? 2 : 1);
            end = LineEnd(text, at);
            var following = text.AsSpan(at, end - at);
            var indent = IndentLength(following);
            var width = Columns(following[..indent], 0);
            if (width < item.Indent || following.Trim().IsEmpty) break;
            if (width > item.Indent)
            {
                // A nested code block can contain unindented marker-like lines.
                if (following[indent..].StartsWith("```") || following[indent..].StartsWith("~~~")) break;
                continue;
            }
            if (Parse(following) is not { } sibling || sibling.Delimiter != item.Delimiter) break;
            var digits = following.Slice(indent, sibling.NumberLength);
            var corrected = expected.ToString(CultureInfo.InvariantCulture);
            expected++;
            if (digits[0] == '0') corrected = corrected.PadLeft(digits.Length, '0');
            if (digits.SequenceEqual(corrected)) continue;
            replacement.Append(text, copied, at + indent - copied).Append(corrected);
            copied = at + indent + digits.Length;
        }
        return new(caret, copied, replacement.ToString(), caret + insertion.Length);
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
