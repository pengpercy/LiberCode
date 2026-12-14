namespace LiberCode.Core.Orchestration;

/// <summary>A transient selection in one visible assistant text block. Offsets are normalized UTF-16 units.</summary>
public sealed record AssistantTextSelector(string Text, int Start, int End, string Prefix, string Suffix)
{
    // Even a newly materialized block stays below the large object threshold.
    public const int BlockLimit = 32 * 1024;
    private const int QuoteLimit = 8192;
    private const int Context = 32;

    public static AssistantTextSelector? Capture(string source, int start, int end)
    {
        if (source.Length > BlockLimit || start < 0 || start >= end || end > source.Length ||
            end - start > QuoteLimit || SplitsPair(source, start) || SplitsPair(source, end)) return null;
        var quote = source[start..end];
        if (quote.All(Space)) return null;
        var first = start;
        var last = end;
        var normalized = Normalize(source, ref first, ref last);
        if (start > 0 && Space(source[start - 1]) && Space(source[start])) first--;
        var left = Math.Max(0, first - Context);
        var right = Math.Min(normalized.Length, last + Context);
        if (SplitsPair(normalized, left)) left++;
        if (SplitsPair(normalized, right)) right--;
        return new(quote, first, last, normalized[left..first], normalized[last..right]);
    }

    public (int Start, int End)? Find(string current)
    {
        if (current.Length > BlockLimit || Text.Length is 0 or > QuoteLimit ||
            Prefix.Length > Context || Suffix.Length > Context || Text.All(Space)) return null;
        var normalized = Normalize(current);
        var quote = Normalize(Text);
        var before = Normalize(Prefix);
        var contextual = before + quote + Normalize(Suffix);
        // Searching the whole context at once includes overlapping matches.
        // The saved position is never a tie breaker for duplicate text.
        var start = normalized.IndexOf(contextual, StringComparison.Ordinal);
        if (start >= 0)
        {
            if (normalized.IndexOf(contextual, start + 1, StringComparison.Ordinal) >= 0) return null;
            start += before.Length;
        }
        else
        {
            start = normalized.IndexOf(quote, StringComparison.Ordinal);
            if (start < 0 || normalized.IndexOf(quote, start + 1, StringComparison.Ordinal) >= 0) return null;
        }
        return (start, start + quote.Length);
    }

    public (int Start, int End)? LocateSelection(string current)
    {
        if (Find(current) is not { } match) return null;
        var first = -1;
        var raw = 0;
        for (var i = 0; i < match.End; i++)
        {
            var offset = raw++;
            if (Space(current[offset]))
                while (raw < current.Length && Space(current[raw])) raw++;
            if (i == match.Start)
            {
                first = offset;
                // Do not absorb more leading/trailing whitespace than was selected.
                if (Space(Text[0]))
                {
                    var count = 1;
                    while (count < Text.Length && Space(Text[count])) count++;
                    first = Math.Max(offset, raw - count);
                }
            }
            if (i == match.End - 1 && Space(Text[^1]))
            {
                var count = 1;
                while (count < Text.Length && Space(Text[^(count + 1)])) count++;
                raw = Math.Min(raw, offset + count);
            }
        }
        if (first < 0 || SplitsPair(current, first) || SplitsPair(current, raw)) return null;
        return (first, raw);
    }

    private static bool SplitsPair(string text, int offset) =>
        offset > 0 && offset < text.Length && char.IsSurrogatePair(text, offset - 1);

    // ECMAScript \s includes BOM but not NEXT LINE.
    private static bool Space(char c) => c == '\uFEFF' || c != '\u0085' && char.IsWhiteSpace(c);

    private static string Normalize(string text)
    {
        var first = 0;
        var last = 0;
        return Normalize(text, ref first, ref last);
    }

    // Count the two normalized boundaries while sizing the result. The usual
    // single-spaced paragraph needs neither a buffer nor any prefix copies.
    private static string Normalize(string text, ref int first, ref int last)
    {
        var changed = false;
        var previousSpace = false;
        var length = 0;
        for (var i = 0; i < text.Length; i++)
        {
            if (i == first) first = length;
            if (i == last) last = length;
            var space = Space(text[i]);
            if (space && (previousSpace || text[i] != ' ')) changed = true;
            if (!space || !previousSpace) length++;
            previousSpace = space;
        }
        if (last == text.Length) last = length;
        if (!changed) return text;
        return string.Create(length, text, static (destination, source) =>
        {
            var position = 0;
            var inSpace = false;
            foreach (var c in source)
            {
                var space = Space(c);
                if (!space || !inSpace) destination[position++] = space ? ' ' : c;
                inSpace = space;
            }
        });
    }
}
