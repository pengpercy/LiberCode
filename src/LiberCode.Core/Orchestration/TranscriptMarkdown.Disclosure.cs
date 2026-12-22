namespace LiberCode.Core.Orchestration;

public static partial class TranscriptMarkdown
{
    public const int MaxDisclosureLines = 384;
    private const int MaxDisclosureChars = 48 * 1024;
    private const string DisclosureOpen = "<details>";
    private const string DisclosureClose = "</details>";
    private const string SummaryOpen = "<summary>";
    private const string SummaryClose = "</summary>";

    public readonly record struct Disclosure(int SourceOffset, int End, string Summary, Range Body, int NextLine);

    public static bool IsDisclosureStart(string line) => line == DisclosureOpen ||
        line.AsSpan().Trim().StartsWith(DisclosureOpen + SummaryOpen, StringComparison.Ordinal);

    // Only standalone blocks with a plain label. Scan once, remembering
    // invalid outer blocks too: rejecting a nested fold must not promote its child.
    // Offsets refer to the original UTF-16 source, before SplitLines folds CRLF.
    public static IReadOnlyDictionary<int, Disclosure> ReadDisclosures(string source, bool streaming = false)
    {
        var result = new Dictionary<int, Disclosure>();
        var depth = 0;
        var row = -1;
        var offset = 0;
        var start = 0;
        var first = 0;
        var summaryRow = 0;
        var bodyStart = 0;
        string? label = null;
        CodeFence? fence = null;
        var comment = false;
        while (offset < source.Length)
        {
            row++;
            var at = offset;
            var separator = source.AsSpan(at).IndexOfAny('\r', '\n');
            var end = separator < 0 ? source.Length : at + separator;
            var line = source.AsSpan(at, end - at);
            offset = end + (end + 1 < source.Length && source[end] == '\r' && source[end + 1] == '\n' ? 2 : 1);
            var trimmed = line.Trim();
            if (fence is { } active)
            {
                if (IsClosingFence(line, active)) fence = null;
                continue;
            }
            if (comment || trimmed.StartsWith("<!--", StringComparison.Ordinal))
            {
                comment = !trimmed.Contains("-->", StringComparison.Ordinal);
                continue;
            }
            fence = ReadFence(line);
            if (fence is not null) continue;

            // The frozen compact-history case uses a complete, attribute-free
            // details/summary/body on one exact source line. Use the tracked
            // details depth, fence and comment state; this is not a general HTML parser.
            if (depth == 0 && TryReadClosedInlineDisclosure(line, at, row, out var inline))
            {
                result.Add(row, inline);
                continue;
            }

            if (trimmed.StartsWith("<details", StringComparison.OrdinalIgnoreCase) && trimmed.Length > 8 &&
                (trimmed[8] == '>' || char.IsWhiteSpace(trimmed[8])))
            {
                label = null;
                if (trimmed.Contains(DisclosureClose, StringComparison.OrdinalIgnoreCase)) continue;
                if (++depth != 1) continue;
                first = row;
                start = at;
                summaryRow = -1;
                if (line.SequenceEqual(DisclosureOpen)) summaryRow = row + 1;
                else if (trimmed.StartsWith(DisclosureOpen + SummaryOpen, StringComparison.Ordinal))
                {
                    summaryRow = row;
                    start += line.Length - line.TrimStart().Length;
                    trimmed = trimmed[DisclosureOpen.Length..];
                }
            }
            if (depth == 0) continue;
            if (trimmed.Equals(DisclosureClose, StringComparison.OrdinalIgnoreCase))
            {
                if (--depth == 0 && label is not null && row > summaryRow + 1 &&
                    row - first <= MaxDisclosureLines && end - start <= MaxDisclosureChars &&
                    (summaryRow == first ? trimmed : line).SequenceEqual(DisclosureClose))
                    result.Add(first, new(start, at + line.IndexOf(DisclosureClose) + DisclosureClose.Length,
                        label, bodyStart..at, row + 1));
                continue;
            }
            if (depth != 1) continue;
            if (trimmed.Contains("<details", StringComparison.OrdinalIgnoreCase) ||
                trimmed.Contains(DisclosureClose, StringComparison.OrdinalIgnoreCase)) label = null;
            if (row != summaryRow || end - start > MaxDisclosureChars) continue;
            var header = first == row ? trimmed : line;
            if (header.Length <= SummaryOpen.Length + SummaryClose.Length ||
                !header.StartsWith(SummaryOpen, StringComparison.Ordinal) ||
                !header.EndsWith(SummaryClose, StringComparison.Ordinal)) continue;
            var summary = header[SummaryOpen.Length..^SummaryClose.Length].Trim();
            if (summary.Length is 0 or > 200 || summary.IndexOfAny('<', '>') >= 0) continue;
            label = summary.ToString();
            bodyStart = end;
        }
        // The live reply can end inside a fold (even inside a code example).
        // A settled, malformed document must still render its unfinished tags literally.
        if (streaming && depth == 1 && label is not null && row > summaryRow &&
            row - first < MaxDisclosureLines && source.Length - start <= MaxDisclosureChars)
        {
            var nextLine = row + (source[^1] is '\r' or '\n' ? 2 : 1);
            result.Add(first, new(start, source.Length, label, bodyStart..source.Length, nextLine));
        }
        return result;
    }

    private static bool TryReadClosedInlineDisclosure(ReadOnlySpan<char> line, int sourceOffset, int row,
        out Disclosure disclosure)
    {
        disclosure = default;
        const string opening = DisclosureOpen + SummaryOpen;
        if (line.Length > MaxDisclosureChars ||
            !line.StartsWith(opening, StringComparison.Ordinal) ||
            !line.EndsWith(DisclosureClose, StringComparison.Ordinal)) return false;
        var contentEnd = line.Length - DisclosureClose.Length;
        if (contentEnd <= opening.Length) return false;
        var summaryEnd = line[opening.Length..contentEnd].IndexOf(SummaryClose, StringComparison.Ordinal);
        if (summaryEnd < 0) return false;
        summaryEnd += opening.Length;
        var summary = line[opening.Length..summaryEnd].Trim();
        if (summary.Length is 0 or > 200 || summary.IndexOfAny('<', '>') >= 0) return false;
        foreach (var ch in summary)
            if (char.IsControl(ch)) return false;

        var bodyStart = summaryEnd + SummaryClose.Length;
        var body = line[bodyStart..contentEnd];
        // Limit this single-line candidate to the bounded lexical subset below.
        // Its body still uses the existing inert Markdown presentation, not an
        // HTML renderer; this does not define new heading or list semantics.
        if (body.IsWhiteSpace() || body.IndexOfAny('<', '>') >= 0 ||
            body.IndexOfAny('[', ']', '`') >= 0 ||
            body.IndexOfAny('*', '_', '~') >= 0 ||
            body.Contains("://", StringComparison.Ordinal)) return false;
        foreach (var ch in body)
            if (char.IsControl(ch) && ch != '\t') return false;

        disclosure = new(sourceOffset, sourceOffset + line.Length, summary.ToString(),
            (sourceOffset + bodyStart)..(sourceOffset + contentEnd), row + 1);
        return true;
    }
}
