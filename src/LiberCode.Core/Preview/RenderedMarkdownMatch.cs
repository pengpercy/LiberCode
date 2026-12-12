using LiberCode.Core.Orchestration;

namespace LiberCode.Core.Preview;

/// <summary>A position in a fully counted, bounded native preview. Row identities survive a recount;
/// a flat occurrence index alone would drift whenever an earlier paragraph gained a match.</summary>
public readonly record struct RenderedMarkdownMatch(int Row, int Occurrence, int Index, int Total)
{
    public static RenderedMarkdownMatch? Resolve(ReadOnlySpan<int> counts, RenderedMarkdownMatch? active, int step = 0)
    {
        var total = 0;
        var index = 0;
        for (var row = 0; row < counts.Length; row++)
        {
            var count = counts[row];
            if (active is { } previous && previous.Row == row)
            {
                // An empty row advances to the next match. A shortened row keeps its last hit.
                index = total + (count == 0 ? 0 : Math.Clamp(previous.Occurrence, 0, count - 1));
            }
            total += count;
        }

        if (total == 0) return null;
        if (index == total) index = 0;
        index = ThreadFindFeedback.Step(index, total, step);
        var offset = index;
        for (var row = 0; row < counts.Length; row++)
        {
            if (offset < counts[row]) return new(row, offset, index, total);
            offset -= counts[row];
        }
        return null;
    }
}
