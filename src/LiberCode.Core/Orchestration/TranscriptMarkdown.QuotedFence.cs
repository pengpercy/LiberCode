namespace LiberCode.Core.Orchestration;

public static partial class TranscriptMarkdown
{
    public readonly record struct QuotedFenceGroup(string Lead, int FenceLine, int NextLine, FencedCodeBlock Fence);

    // An ordinary one-level quote: prose, one explicit blank quote line, then a closed fence.
    public static bool IsQuotedFenceGroupStart(string[] lines, int i) =>
        i >= 0 && i <= lines.Length - 3 && SingleQuote(lines[i], out var lead) &&
        !lead.Trim().IsEmpty && !lead.TrimStart().StartsWith("[!", StringComparison.Ordinal) &&
        SingleQuote(lines[i + 1], out var blank) && blank.Trim().IsEmpty &&
        ReadFenceBlockStart(lines[i + 2], out var depth) is not null && depth == 1;

    public static QuotedFenceGroup? ReadQuotedFenceGroup(string[] lines, int i, out bool pending)
    {
        pending = false;
        if (!IsQuotedFenceGroupStart(lines, i)) return null;
        SingleQuote(lines[i], out var lead);
        var next = i + 2;
        if (ReadFenceBlock(lines, ref next) is not { QuoteDepth: 1 } fence) return null;
        if (!fence.IsClosed)
        {
            pending = next >= lines.Length;
            return null;
        }
        return new(lead.Trim().ToString(), i + 2, next, fence);
    }

    private static bool SingleQuote(ReadOnlySpan<char> source, out ReadOnlySpan<char> body)
    {
        body = source;
        return ReadQuotePrefixes(ref body, maximumDepth: 2) == 1;
    }
}
