using System.Text;

namespace LiberCode.Core.Orchestration;

public static partial class TranscriptMarkdown
{
    /// <summary>Classifies Markdown prose without letting a code sample or web address vote.</summary>
    public static ProseDirection? ResolveProseDirection(string source)
    {
        // This is optional presentation, not another parser, and it never changes
        // the actual Markdown or prevents a large transcript from rendering.
        if (source.Length is 0 or > 128_000) return null;
        var lines = SplitLines(MaskMarkdownFrontmatter(source));
        var outsideFences = new StringBuilder();
        (CodeFence Fence, int Depth)? open = null;
        foreach (var line in lines)
        {
            ReadOnlySpan<char> candidate = line;
            if (open is { } held)
            {
                if (ReadQuotePrefixes(ref candidate, held.Depth) == held.Depth)
                {
                    if (IsClosingFence(candidate, held.Fence)) open = null;
                    continue;
                }
                // A shallower line is back in the enclosing prose.
                open = null;
            }
            if (ReadFenceBlockStart(line, out var depth) is { } fence)
            {
                open = (fence, depth);
                outsideFences.Append(' ');
            }
            else outsideFences.Append(line);
            outsideFences.Append('\n');
        }

        var visible = outsideFences.ToString();
        var prose = new StringBuilder(visible.Length);
        var unmatchedRuns = 0;
        for (var index = 0; index < visible.Length;)
        {
            if (visible[index] == '`' && (index == 0 || visible[index - 1] != '`'))
            {
                if (TryReadInlineCode(visible, index, out _, out var codeEnd))
                {
                    prose.Append(' ');
                    index = codeEnd;
                    continue;
                }
                // Distinct unmatched runs can each scan the remainder.
                if (++unmatchedRuns >= 32) return null;
            }
            if (visible[index] is 'h' or 'H' && ChatWebUrls.TryReadBare(visible, index, out var urlEnd, out _))
            {
                prose.Append(' ');
                index = urlEnd;
            }
            else prose.Append(visible[index++]);
        }
        return ChatProseDirection.Resolve(prose.ToString());
    }
}
