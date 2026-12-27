// Native visual projection of T3 list indentation rules at 15a3ce8; see docs/test-parity/t3-license.txt.
using System.Text;

namespace LiberCode.Core.Orchestration;

public static partial class TranscriptMarkdown
{
    public sealed record NativeListBlock(string Text, string? FenceLanguage = null, int OpeningLine = -1);
    public sealed record NativeListItem(int Indent, int? Number, bool? TaskChecked, IReadOnlyList<NativeListBlock> Blocks);

    /// <summary>Apply a rendered task's source row without normalizing the document or searching by label.</summary>
    public static string? SetRenderedTask(string source, int row, bool done)
    {
        if (row < 0) return null;
        var at = 0;
        for (var index = 0; index < row; index++)
        {
            var next = source.AsSpan(at).IndexOfAny('\r', '\n');
            if (next < 0) return null;
            at += next + 1;
            if (source[at - 1] == '\r' && at < source.Length && source[at] == '\n') at++;
        }
        var tail = source.AsSpan(at);
        var boundary = tail.IndexOfAny('\r', '\n');
        var line = (boundary < 0 ? tail : tail[..boundary]).ToString();
        if (ListMarker(line) is not { } marker) return null;
        var first = marker.Text.TrimStart(' ', '\t');
        MaskMarkdownFrontmatter(source, out var hidden);
        if (TaskState(first) is not { } current || current == done || at < hidden ||
            Composer.MarkdownCodeIndentation.IsLiteralCodeLine(source, at)) return null;
        if (first.AsSpan(3).Trim().IsEmpty && !HasTaskContinuation(line, tail[line.Length..])) return null;
        var markerOffset = at + line.Length - first.Length;
        return SetTaskMarkerChecked(source, markerOffset, done);
    }

    /// <summary>Pure lexical replacement at the opening bracket of a task marker.
    /// The caller must already have identified and authorized the rendered task.
    /// Invalid offsets or non-task markers leave the entire source unchanged.</summary>
    public static string SetTaskMarkerChecked(string source, int markerOffset, bool done)
    {
        if (markerOffset < 0 || markerOffset > source.Length - 3 ||
            source[markerOffset] != '[' || source[markerOffset + 1] is not (' ' or 'x' or 'X') ||
            source[markerOffset + 2] != ']') return source;
        return string.Concat(source.AsSpan(0, markerOffset + 1), done ? "x" : " ", source.AsSpan(markerOffset + 2));
    }

    // A marker alone can own a label on the next line. Ask the renderer's
    // list parser about just those two rows, not a later paragraph or sibling.
    private static bool HasTaskContinuation(string opener, ReadOnlySpan<char> rest)
    {
        if (rest.IsEmpty) return false;
        var next = rest[(rest.StartsWith("\r\n", StringComparison.Ordinal) ? 2 : 1)..];
        var end = next.IndexOfAny('\r', '\n');
        if (end >= 0) next = next[..end];
        var index = 0;
        return ReadNativeListItem([opener, next.ToString()], ref index) is { Blocks: [{ FenceLanguage: null }] };
    }

    private static bool? TaskState(string first) =>
        first.Length >= 3 && first[0] == '[' && first[1] is ' ' or 'x' or 'X' && first[2] == ']' &&
        (first.Length == 3 || first[3] is ' ' or '\t') ? first[1] is 'x' or 'X' : null;

    public static NativeListItem? ReadNativeListItem(string[] lines, ref int index, CancellationToken cancellation = default)
    {
        if ((uint)index >= (uint)lines.Length || ListMarker(lines[index]) is not { } marker) return null;
        cancellation.ThrowIfCancellationRequested();
        var openerIndex = index;
        var opener = lines[index];
        var contentColumn = marker.Indent;
        if (char.IsAsciiDigit(opener[contentColumn]))
            while (contentColumn < opener.Length && char.IsAsciiDigit(opener[contentColumn])) contentColumn++;
        contentColumn++; // one bullet or the ordered delimiter
        var minimumContentColumn = contentColumn + 1;
        while (contentColumn < opener.Length && opener[contentColumn] is ' ' or '\t') contentColumn++;
        var first = marker.Text.TrimStart(' ', '\t');
        var taskChecked = TaskState(first);
        if (taskChecked is not null) first = first[3..].TrimStart(' ', '\t');

        var blocks = new List<NativeListBlock>();
        var prose = new StringBuilder();
        (CodeFence Fence, int Row, StringBuilder Text, int Lines)? code = null;
        Add(first, openerIndex, mayStartFence: true);
        for (index++; index < lines.Length;)
        {
            cancellation.ThrowIfCancellationRequested();
            var raw = lines[index];
            var indent = LeadingIndent(raw);
            if (code is { } inside)
            {
                if (index == lines.Length - 1 && raw.Length == 0) break;
                if (raw.Length != indent && indent < contentColumn) break;
                var body = raw.AsSpan(Math.Min(contentColumn, indent));
                if (IsClosingFence(body, inside.Fence)) FinishCode();
                else
                {
                    if (inside.Lines > 0) inside.Text.Append('\n');
                    inside.Text.Append(body);
                    code = (inside.Fence, inside.Row, inside.Text, inside.Lines + 1);
                }
                index++;
                continue;
            }

            if (string.IsNullOrWhiteSpace(raw))
            {
                var next = index + 1;
                while (next < lines.Length && string.IsNullOrWhiteSpace(lines[next]))
                {
                    cancellation.ThrowIfCancellationRequested();
                    next++;
                }
                if (next >= lines.Length || ListMarker(lines[next]) is not null || LeadingIndent(lines[next]) < contentColumn) break;
                FinishProse();
                index = next;
                continue;
            }

            if (indent <= marker.Indent || ListMarker(raw) is not null) break;
            var relative = raw[Math.Min(contentColumn, indent)..];
            Add(relative, index, mayStartFence: indent >= Math.Max(minimumContentColumn, contentColumn));
            index++;
        }
        FinishCode();
        FinishProse();
        return new(marker.Indent, marker.Number, taskChecked, blocks.ToArray());

        static int LeadingIndent(string line)
        {
            var count = 0;
            while (count < line.Length && line[count] is ' ' or '\t') count++;
            return count;
        }

        void Add(string text, int row, bool mayStartFence)
        {
            if (mayStartFence && ReadFence(text) is { } fence)
            {
                FinishProse();
                code = (fence, row, new StringBuilder(), 0);
                return;
            }
            var trimmed = text.Trim();
            if (trimmed.Length == 0) return;
            if (prose.Length > 0) prose.Append('\n');
            prose.Append(trimmed);
        }

        void FinishProse()
        {
            if (prose.Length == 0) return;
            blocks.Add(new(prose.ToString()));
            prose.Clear();
        }

        void FinishCode()
        {
            if (code is not { } inside) return;
            blocks.Add(new(inside.Text.ToString(), inside.Fence.Language, inside.Row));
            code = null;
        }
    }
}
