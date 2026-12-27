namespace LiberCode.Core.Preview;

/// <summary>Exact source range relocation for a single insertion before a unique unchanged selection.</summary>
public static class FileReviewRangeRelocation
{
    // Retain the original character budget and selected-range cap. The row
    // budget bounds each unique-pattern scan to at most 4096 * 200 comparisons.
    private const int MaximumDocumentRows = 4096;

    public static (int First, int Last)? Relocate(string before, string after, int first, int last)
    {
        if (before.Length is 0 or > 65536 || after.Length is 0 or > 65536 || first < 1 || last < first ||
            last - first >= FileReviewComment.MaximumSelectedLines) return null;
        var oldRows = PreviewTextDecoder.SplitSourceLines(before);
        var newRows = PreviewTextDecoder.SplitSourceLines(after);
        var oldCount = LogicalRows(oldRows);
        var newCount = LogicalRows(newRows);
        if (oldCount > MaximumDocumentRows || newCount > MaximumDocumentRows ||
            last > oldCount || newCount < oldCount || (oldRows[^1].Length == 0) != (newRows[^1].Length == 0))
            return null;
        var selected = oldRows.AsSpan(first - 1, last - first + 1);
        var shift = newCount - oldCount;
        if (!UniqueAt(oldRows.AsSpan(0, oldCount), selected, first - 1) ||
            !UniqueAt(newRows.AsSpan(0, newCount), selected, first - 1 + shift)) return null;

        // Find the earliest differing row, then verify the ENTIRE old suffix,
        // not only the anchor bytes. Require the insertion before the selection.
        var prefix = 0;
        while (prefix < first - 1 && oldRows[prefix] == newRows[prefix]) prefix++;
        return oldRows.AsSpan(prefix, oldCount - prefix)
            .SequenceEqual(newRows.AsSpan(prefix + shift, oldCount - prefix))
            ? (first + shift, last + shift) : null;
    }

    private static int LogicalRows(string[] rows) => rows[^1].Length == 0 ? rows.Length - 1 : rows.Length;

    private static bool UniqueAt(ReadOnlySpan<string> rows, ReadOnlySpan<string> pattern, int expected)
    {
        var count = 0;
        for (var i = 0; i <= rows.Length - pattern.Length; i++)
        {
            if (!rows.Slice(i, pattern.Length).SequenceEqual(pattern)) continue;
            if (i != expected || ++count != 1) return false;
        }
        return count == 1;
    }
}
