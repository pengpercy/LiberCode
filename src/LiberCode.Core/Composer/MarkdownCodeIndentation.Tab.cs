using System.Text;

namespace LiberCode.Core.Composer;

public readonly record struct MarkdownCodeTabEdit(int Start, int End, string Replacement, int Anchor, int Head);

public static partial class MarkdownCodeIndentation
{
    /// <summary>Shift only lines touched inside one literal fence. Null leaves Tab to the normal editor.</summary>
    public static MarkdownCodeTabEdit? Tab(string text, int anchor, int head, bool outdent)
    {
        if ((uint)anchor > (uint)text.Length || (uint)head > (uint)text.Length) return null;
        var from = Math.Min(anchor, head);
        var to = Math.Max(anchor, head);
        var range = MarkdownEditorRange.Create(text, from, to, "\n");
        if (range.Start != from || range.End != to) return null;

        var fence = '\0';
        var count = 0;
        var nextAnchor = anchor;
        var nextHead = head;
        var start = -1;
        var copied = 0;
        StringBuilder? replacement = null;
        for (var at = 0; at <= to;)
        {
            var tail = text.AsSpan(at);
            var boundary = tail.IndexOfAny('\r', '\n');
            var line = boundary < 0 ? tail : tail[..boundary];
            var end = at + line.Length;
            var syntax = Fence(line);
            if (end < from)
            {
                if (fence == '\0')
                {
                    if (syntax.Count >= 3 && syntax.CanOpen) (fence, count) = (syntax.Marker, syntax.Count);
                }
                else if (Closes(syntax, fence, count)) fence = '\0';
            }
            else
            {
                // Even a second fence with identical metadata is a different block.
                if (fence == '\0' || Closes(syntax, fence, count)) return null;
                if (!outdent && from == to) return new(from, to, "  ", from + 2, from + 2);

                // A selection ending exactly at the next line start does not touch its text.
                if (!line.IsEmpty && (at < to || from == to))
                {
                    var remove = !outdent ? 0 : line.StartsWith("  ") ? 2 : line[0] is ' ' or '\t' ? 1 : 0;
                    if (remove > 0 && Closes(Fence(line[remove..]), fence, count))
                        return new(from, from, "", anchor, head); // don't turn literal code into a closing fence
                    if (!outdent || remove > 0)
                    {
                        if (replacement is null)
                        {
                            start = copied = at;
                            replacement = new StringBuilder();
                        }
                        replacement.Append(text, copied, at - copied);
                        if (!outdent) replacement.Append("  ");
                        copied = at + remove;
                        nextAnchor += Delta(anchor, at, remove);
                        nextHead += Delta(head, at, remove);
                    }
                }
                if (end >= to)
                {
                    // Shift+Tab at column zero stays in this editor without creating an undo entry.
                    return replacement is null ? new(from, from, "", anchor, head)
                        : new(start, copied, replacement.ToString(), nextAnchor, nextHead);
                }
            }
            if (end == text.Length) break;
            at = end + (text[end] == '\r' && end + 1 < text.Length && text[end + 1] == '\n' ? 2 : 1);
        }
        return null;

        static int Delta(int position, int lineStart, int remove) =>
            position < lineStart ? 0 : remove == 0 ? 2 : -Math.Min(remove, position - lineStart);
    }
}
