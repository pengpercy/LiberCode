using System.Text;

namespace LiberCode.Core.Orchestration;

/// <summary>Display-only hard breaks in a complete bounded literal authored paragraph.</summary>
public sealed class AuthoredHardBreakProjection
{
    private const int MaximumSourceLength = 16_384;
    private const int MaximumLines = 256;
    private readonly string _raw;
    private readonly int[] _boundaries;
    public string Display { get; }

    private AuthoredHardBreakProjection(string raw, string display, int[] boundaries) =>
        (_raw, Display, _boundaries) = (raw, display, boundaries);

    public static AuthoredHardBreakProjection? TryCreate(string source, CancellationToken cancellation = default)
    {
        cancellation.ThrowIfCancellationRequested();
        if (source.Length == 0 || source.Length > MaximumSourceLength ||
            !source.Contains('\n') || source.Contains("www.", StringComparison.OrdinalIgnoreCase)) return null;
        var display = new StringBuilder(source.Length);
        var boundaries = new List<int>(source.Length + 1) { 0 };
        var changed = false;
        var lineCount = 0;
        for (var start = 0; start < source.Length;)
        {
            cancellation.ThrowIfCancellationRequested();
            if (++lineCount > MaximumLines) return null;
            var relative = source.AsSpan(start).IndexOfAny('\r', '\n');
            var end = relative < 0 ? source.Length : start + relative;
            var after = end;
            if (end < source.Length)
            {
                if (source[end] == '\r' &&
                    (end + 1 == source.Length || source[end + 1] != '\n')) return null;
                after = end + (source[end] == '\r' ? 2 : 1);
                // Trailing empty physical lines use the existing bubble policy.
                if (after == source.Length) return null;
            }
            var contentEnd = end;
            if (after != end)
            {
                if (contentEnd > start && source[contentEnd - 1] == '\\')
                {
                    contentEnd--;
                    changed = true;
                }
                else
                {
                    var trimmed = end;
                    while (trimmed > start && source[trimmed - 1] == ' ') trimmed--;
                    if (end - trimmed >= 2)
                    {
                        contentEnd = trimmed;
                        changed = true;
                    }
                }
            }

            // No container, markup, URL/path, escaping, entities, code, or
            // blank lines. Protect ordinary native literal behavior whenever
            // the complete same paragraph cannot establish this narrow shape.
            var content = source.AsSpan(start, contentEnd - start);
            var trimmedContent = content.TrimStart(" \t");
            if (trimmedContent.IsEmpty || trimmedContent.TrimEnd(" \t").IsEmpty ||
                lineCount == 1 && (content.Length - trimmedContent.Length >= 4 ||
                    content[..(content.Length - trimmedContent.Length)].Contains('\t')))
                return null;
            var digits = 0;
            while (digits < trimmedContent.Length && char.IsAsciiDigit(trimmedContent[digits])) digits++;
            if (digits > 0 && digits + 1 < trimmedContent.Length &&
                trimmedContent[digits] == '.' && trimmedContent[digits + 1] is ' ' or '\t') return null;
            foreach (var ch in content)
                if (!char.IsAsciiLetterOrDigit(ch) && ch is not (' ' or '\t' or '.' or ',' or '!' or '?'))
                    return null;
            // Disallow whitespace immediately before escaped hard break:
            // that mixed spelling is outside the admitted frozen vector.
            if (after != end && contentEnd == end - 1 && source[end - 1] == '\\' &&
                content[^1] is ' ' or '\t') return null;

            for (var i = start; i < contentEnd; i++)
            {
                display.Append(source[i]);
                boundaries.Add(i + 1);
            }
            if (after != end)
            {
                // The visible newline owns the original hidden delimiter and
                // the exact LF/CRLF bytes. A selection ending before this
                // newline does not include its hidden suffix.
                display.Append('\n');
                boundaries.Add(after);
            }
            start = after;
        }
        return changed ? new(source, display.ToString(), boundaries.ToArray()) : null;
    }

    public bool HasSameSource(AuthoredHardBreakProjection? other) =>
        other is not null && string.Equals(_raw, other._raw, StringComparison.Ordinal);

    public int RawOccurrenceOffset(int visibleOffset)
    {
        visibleOffset = Math.Clamp(visibleOffset, 0, Display.Length);
        if (visibleOffset == Display.Length || Display[visibleOffset] != '\n')
            return _boundaries[visibleOffset];
        var lf = _boundaries[visibleOffset + 1] - 1;
        return lf > 0 && _raw[lf - 1] == '\r' ? lf - 1 : lf;
    }

    public string CopyRawRange(int start, int end)
    {
        start = Math.Clamp(start, 0, Display.Length);
        end = Math.Clamp(end, start, Display.Length);
        return _raw[_boundaries[start].._boundaries[end]];
    }
}
