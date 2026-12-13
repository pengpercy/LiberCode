namespace LiberCode.Core.Preview;

/// <summary>Offsets into the retained, bounded read-only preview, independent of mounted controls.</summary>
public sealed record MarkdownSourceSearch(IReadOnlyList<MarkdownSourceSearch.Hit> Hits, bool Truncated)
{
    public readonly record struct Hit(int Section, int Offset, string Snippet);
    public const int MaximumQuery = 160;
    public const int MaximumHits = 512;

    public static MarkdownSourceSearch Find(IReadOnlyList<ReadOnlyMarkdownPreview> sections, string? query)
    {
        if (string.IsNullOrWhiteSpace(query) || query.Length > MaximumQuery || query.AsSpan().ContainsAny('\r', '\n'))
            return new([], false);

        var hits = new List<Hit>();
        Span<char> bridge = stackalloc char[2 * MaximumQuery];
        var skip = 0;
        for (var section = 0; section < sections.Count; section++)
        {
            var text = sections[section].Source.AsSpan();
            var offset = skip;
            skip = 0;
            while (offset < text.Length)
            {
                var relative = text[offset..].IndexOf(query, StringComparison.OrdinalIgnoreCase);
                if (relative < 0) break;
                if (hits.Count == MaximumHits) return new(hits, true);
                var start = offset + relative;
                offset = start + query.Length;
                hits.Add(new(section, start, Excerpt(text, start, offset)));
            }

            // Decode splits an oversized single line at a physical chunk boundary.
            // Check only the two short edges, never concatenate the full document.
            if (query.Length == 1 || offset >= text.Length || text[^1] is '\n' or '\r' || section + 1 == sections.Count) continue;
            var next = sections[section + 1].Source.AsSpan();
            var left = Math.Min(text.Length - offset, query.Length - 1);
            var right = Math.Min(next.Length, query.Length - 1);
            text[^left..].CopyTo(bridge);
            next[..right].CopyTo(bridge[left..]);
            ReadOnlySpan<char> edge = bridge[..(left + right)];
            var across = edge.IndexOf(query.AsSpan(), StringComparison.OrdinalIgnoreCase);
            if (across < 0) continue;
            if (hits.Count == MaximumHits) return new(hits, true);
            hits.Add(new(section, text.Length - left + across, Excerpt(edge, across, across + query.Length)));
            skip = across + query.Length - left;
        }
        return new(hits, false);
    }

    private static string Excerpt(ReadOnlySpan<char> source, int start, int end)
    {
        var left = Math.Max(0, start - 24);
        var right = Math.Min(source.Length, end + 32);
        if (left > 0 && char.IsLowSurrogate(source[left])) left--;
        if (right < source.Length && char.IsLowSurrogate(source[right])) right++;
        return (left > 0 ? "…" : "") + source[left..right].ToString().Replace('\r', ' ').Replace('\n', ' ').Trim() +
            (right < source.Length ? "…" : "");
    }
}
