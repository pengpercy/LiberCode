namespace LiberCode.Core.Orchestration;

/// <summary>Projects the literal native plan card without changing the original plan.</summary>
public readonly record struct ProviderPlanDisplay(string? Title, string Body)
{
    public static ProviderPlanDisplay Analyze(string raw, CancellationToken cancellation = default)
    {
        TranscriptMarkdown.CodeFence? fence = null;
        var inComment = false;
        var hasPreamble = false;
        for (var row = raw.StartsWith('\uFEFF') ? 1 : 0; row < raw.Length;)
        {
            cancellation.ThrowIfCancellationRequested();
            var line = ReadLine(raw, row, out var next);
            var left = line.TrimStart(' ');
            if (fence is { } open)
            {
                if (TranscriptMarkdown.IsClosingFence(line, open)) fence = null;
            }
            else if (inComment)
            {
                if (line.IndexOf("-->", StringComparison.Ordinal) >= 0) inComment = false;
            }
            else if (TranscriptMarkdown.ReadFence(line) is { } opener) fence = opener;
            else if (line.Length - left.Length <= 3 && left.StartsWith("<!--", StringComparison.Ordinal))
                inComment = left.IndexOf("-->", StringComparison.Ordinal) < 0;
            else if (AtxText(line) is { } title)
            {
                var tail = SkipBlankRows(raw, next, cancellation);
                if (tail < raw.Length &&
                    string.Equals(AtxText(ReadLine(raw, tail, out var afterSummary)), "Summary", StringComparison.OrdinalIgnoreCase))
                    tail = SkipBlankRows(raw, afterSummary, cancellation);
                return new(title, hasPreamble ? string.Concat(raw.AsSpan(0, row), raw.AsSpan(tail)) : raw[tail..]);
            }
            hasPreamble |= !line.Trim().IsEmpty;
            row = next;
        }
        return new(null, raw);
    }

    private static int SkipBlankRows(string raw, int row, CancellationToken cancellation)
    {
        while (row < raw.Length)
        {
            cancellation.ThrowIfCancellationRequested();
            if (!ReadLine(raw, row, out var next).Trim().IsEmpty) break;
            row = next;
        }
        return row;
    }

    private static ReadOnlySpan<char> ReadLine(string raw, int start, out int next)
    {
        var rest = raw.AsSpan(start);
        var length = rest.IndexOfAny('\r', '\n');
        if (length < 0) { next = raw.Length; return rest; }
        next = start + length + 1;
        if (rest[length] == '\r' && next < raw.Length && raw[next] == '\n') next++;
        return rest[..length];
    }

    private static string? AtxText(ReadOnlySpan<char> raw)
    {
        var line = raw.TrimStart(' ');
        if (raw.Length - line.Length > 3) return null;
        var count = 0;
        while (count < line.Length && line[count] == '#') count++;
        if (count is < 1 or > 6 || count >= line.Length || line[count] is not (' ' or '\t')) return null;
        var contents = line[count..].TrimEnd(" \t");
        var end = contents.Length;
        while (end > 0 && contents[end - 1] == '#') end--;
        if (end == 0) return null;
        if (end != contents.Length && contents[end - 1] is ' ' or '\t') contents = contents[..end];
        contents = contents.Trim();
        return contents.IsEmpty ? null : contents.ToString();
    }
}
