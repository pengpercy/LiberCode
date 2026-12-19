using System.Globalization;
using System.Text;

namespace LiberCode.Core.Composer;

public sealed record MarkdownOrderedIndentEdit(int Start, int End, string Replacement, int Caret);

/// <summary>Edits Markdown list indentation and numbering in the native composer.</summary>
public static class MarkdownOrderedListIndent
{
    public static MarkdownOrderedIndentEdit? NestFirstChild(string text, int caret) =>
        ShiftFirstChild(text, caret, outdent: false);

    public static MarkdownOrderedIndentEdit? OutdentFirstChild(string text, int caret) =>
        ShiftFirstChild(text, caret, outdent: true);

    private static MarkdownOrderedIndentEdit? ShiftFirstChild(string text, int caret, bool outdent)
    {
        if (caret <= 0 || caret > text.Length ||
            caret < text.Length && text[caret - 1] == '\r' && text[caret] == '\n' ||
            MarkdownCodeIndentation.IsLiteralCodeLine(text, caret))
            return null;

        var start = LineStart(text, caret);
        var end = LineEnd(text, caret);
        var line = text.AsSpan(start, end - start);
        if (start <= 0 || ParseTabItem(line) is not { } item || caret < start + item.Content ||
            MarkdownEditorRange.Create(text, caret, caret, "\n").Start != caret)
            return null;

        var previousEnd = start - 1;
        if (previousEnd > 0 && text[previousEnd] == '\n' && text[previousEnd - 1] == '\r') previousEnd--;
        var previousStart = LineStart(text, previousEnd);
        var previousLine = text.AsSpan(previousStart, previousEnd - previousStart);
        if (ParseTabItem(previousLine) is not { } parent || parent.Indent > 3 || parent.Delimiter != item.Delimiter ||
            item.Indent != (outdent ? parent.ContentColumn : parent.Indent) ||
            MarkdownCodeIndentation.IsLiteralCodeLine(text, previousStart))
            return null;

        // Only shift the first child at the tail. Outdenting must check the
        // destination level too: neither existing siblings nor nested text move.
        if (end < text.Length)
        {
            var nextStart = end + (text[end] == '\r' && end + 1 < text.Length && text[end + 1] == '\n' ? 2 : 1);
            var following = text.AsSpan(nextStart, LineEnd(text, nextStart) - nextStart);
            if (!following.Trim().IsEmpty &&
                (Columns(following[..IndentLength(following)], 0) > parent.Indent ||
                    Parse(following, forExit: outdent || item.NumberLength == 0) is { } sibling && sibling.Indent == parent.Indent))
                return null;
        }
        var replacement = previousLine[..parent.IndentLength].ToString();
        if (!outdent) replacement += new string(' ', parent.ContentColumn - parent.Indent);
        var replacedEnd = start + item.IndentLength + item.NumberLength;
        if (item.NumberLength != 0)
        {
            if (outdent && (item.NumberLength != 1 || line[item.IndentLength] != '1')) return null;
            replacement += outdent
                ? NextNumber(int.Parse(previousLine.Slice(parent.IndentLength, parent.NumberLength),
                    CultureInfo.InvariantCulture), parent.NumberLength)
                : "1";
        }
        else
        {
            // Include the bullet so even at column zero this is one native range replacement.
            replacedEnd++;
            replacement += item.Delimiter;
        }
        return new(start, replacedEnd, replacement, caret - (replacedEnd - start) + replacement.Length);
    }

    private static Marker? ParseTabItem(ReadOnlySpan<char> line)
    {
        if (Parse(line, forExit: true) is not { } marker || line[marker.Content..].Trim().IsEmpty)
            return null;
        if (marker.Delimiter is '-' or '*')
        {
            var count = 0;
            foreach (var c in line)
            {
                if (c == marker.Delimiter) count++;
                else if (c is not (' ' or '\t')) return marker;
            }
            if (count >= 3) return null; // A thematic break is not a bullet item.
        }
        return marker;
    }

    /// <summary>Remove a bare marker, or replace it with the next item of its enclosing list.</summary>
    public static MarkdownOrderedIndentEdit? ExitEmptyAtCaret(string text, int caret)
    {
        if (caret <= 0 || caret > text.Length || text[caret - 1] is not (' ' or '\t') ||
            caret < text.Length && text[caret] is not ('\r' or '\n')) return null;
        var start = LineStart(text, caret);
        var line = text.AsSpan(start, caret - start);
        if (Parse(line, forExit: true) is not { } item) return null;
        var body = line[item.Content..];
        if (!body.IsEmpty && !(IsTask(body) && body[3..].Trim().IsEmpty) ||
            MarkdownCodeIndentation.IsLiteralCodeLine(text, caret)) return null;

        // Walk adjacent list lines only. Subsequent presses may cross earlier
        // siblings or deeper descendants, but never skip prose or blank lines.
        var at = start;
        while (item.Indent > 0 && at > 0)
        {
            var end = at - 1;
            if (end > 0 && text[end] == '\n' && text[end - 1] == '\r') end--;
            at = LineStart(text, end);
            var above = text.AsSpan(at, end - at);
            if (Parse(above, forExit: true) is not { } parent) break;
            if (parent.Indent >= item.Indent) continue;
            var indent = above[..parent.IndentLength].ToString();
            var suffix = IsTask(above[parent.Content..]) ? " [ ] " : " ";
            if (parent.NumberLength == 0)
            {
                var marker = indent + parent.Delimiter + suffix;
                return new(start, caret, marker, start + marker.Length);
            }

            var number = int.Parse(above.Slice(parent.IndentLength, parent.NumberLength), CultureInfo.InvariantCulture);
            var next = indent + NextNumber(number, parent.NumberLength) + parent.Delimiter + suffix;
            return RenumberSiblings(text, parent, number, start, caret, caret, next);
        }

        // An indented line with no visible parent may be literal code.
        return item.Indent > 3 ? null : new(start, caret, "", start);
    }

    private static bool IsTask(ReadOnlySpan<char> body) =>
        body.Length >= 3 && body[0] == '[' && body[1] is 'x' or 'X' or ' ' && body[2] == ']' &&
        (body.Length == 3 || body[3] is ' ' or '\t');

    private const int MaxNumber = 999_999_999;

    private static string NextNumber(int number, int width) =>
        Math.Min(number + 1, MaxNumber).ToString(CultureInfo.InvariantCulture).PadLeft(width, '0');

    /// <summary>Join ordinary prose after a single blank line to the last top-level numbered item.</summary>
    public static MarkdownOrderedIndentEdit? JoinParagraphAtCaret(string text, int caret)
    {
        if (caret < 2 || caret >= text.Length || !Rune.TryGetRuneAt(text, caret, out var first) ||
            !Rune.IsLetterOrDigit(first)) return null;
        var gap = caret;
        for (var i = 0; i < 2; i++)
        {
            if (gap == 0 || text[gap - 1] is not ('\r' or '\n')) return null;
            if (text[--gap] == '\n' && gap > 0 && text[gap - 1] == '\r') gap--;
        }

        var start = LineStart(text, gap);
        var line = text.AsSpan(start, gap - start);
        if (Parse(line) is not { Indent: 0 } item || item.ContentColumn != item.Content ||
            IsTask(line[item.Content..]) || Parse(line[item.Content..], forExit: true) is not null ||
            line[item.Content] is '>' or '#' or '<' or '~' or '`' ||
            line.EndsWith("  ") || line[^1] == '\\' || MarkdownCodeIndentation.IsLiteralCodeLine(text, start))
            return null;

        var end = LineEnd(text, caret);
        var paragraph = text.AsSpan(caret, end - caret);
        if (Parse(paragraph, forExit: true) is not null || paragraph.Contains('|') ||
            paragraph.Length is >= 2 and <= 10 && paragraph[^1] is '.' or ')' &&
            !paragraph[..^1].ContainsAnyExceptInRange('0', '9')) return null;
        if (end < text.Length)
        {
            // A setext heading is not a paragraph. Leave all subsequent lines untouched.
            var next = end + (text[end] == '\r' && end + 1 < text.Length && text[end + 1] == '\n' ? 2 : 1);
            var underline = text.AsSpan(next, LineEnd(text, next) - next).Trim();
            if (!underline.IsEmpty && (underline.Trim('=').IsEmpty || underline.Trim('-').IsEmpty)) return null;
        }
        return new(gap, caret, "", gap);
    }

    /// <summary>Split the current item, updating only subsequent siblings in this list.</summary>
    public static MarkdownOrderedIndentEdit? ContinueAtCaret(string text, int caret, string defaultNewLine,
        bool continueTasks = true)
    {
        if (caret <= 0 || caret > text.Length) return null;
        var start = LineStart(text, caret);
        var end = LineEnd(text, caret);
        var line = text.AsSpan(start, end - start);
        if (Parse(line) is not { } item || item.Indent > 3 || caret < start + item.Content ||
            MarkdownCodeIndentation.IsLiteralCodeLine(text, caret))
            return null;

        var body = line[item.Content..];
        var task = IsTask(body);
        if (task && !continueTasks) return null;
        if (task)
        {
            var content = body[3..].TrimStart();
            if (content.IsEmpty || caret < end - content.Length) return null;
        }

        var range = MarkdownEditorRange.Create(text, caret, caret, defaultNewLine);
        if (range.Start != caret || range.End != caret) return null;
        var number = int.Parse(line.Slice(item.IndentLength, item.NumberLength), CultureInfo.InvariantCulture);
        var next = NextNumber(number, item.NumberLength);
        var insertion = range.NewLine + line[..item.IndentLength].ToString() + next + item.Delimiter + (task ? " [ ] " : " ");

        return RenumberSiblings(text, item, number, caret, caret, end, insertion);
    }

    private static MarkdownOrderedIndentEdit RenumberSiblings(
        string text, Marker item, int number, int start, int copied, int end, string insertion)
    {
        // Build one replacement up to the last changed digit. Unmodified text,
        // including the split suffix and the original line endings, is verbatim.
        var replacement = new StringBuilder(insertion);
        var expected = number + 2;
        while (end < text.Length && expected <= MaxNumber)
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
        return new(start, copied, replacement.ToString(), start + insertion.Length);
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

    private static Marker? Parse(ReadOnlySpan<char> line, bool forExit = false)
    {
        var start = IndentLength(line);
        var at = start;
        while (at < line.Length && char.IsAsciiDigit(line[at])) at++;
        var digits = at - start;
        if (at + 1 >= line.Length || line[at + 1] is not (' ' or '\t')) return null;
        if (digits == 0)
        {
            if (!forExit || line[at] is not ('-' or '*' or '+')) return null;
        }
        else if (digits > 9 || line[at] is not ('.' or ')')) return null;
        var delimiter = line[at++];
        var padding = at;
        while (at < line.Length && line[at] is ' ' or '\t') at++;
        if (!forExit && line[at..].Trim().IsEmpty) return null;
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
