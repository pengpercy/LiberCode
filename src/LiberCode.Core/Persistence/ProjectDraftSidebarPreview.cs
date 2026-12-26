using System.Globalization;
using System.Text;

namespace LiberCode.Core.Persistence;

public sealed record ProjectDraftSidebarSnapshot(string DraftId, string Revision, string Preview)
{
    // Bounded read metadata only; no raw body escapes this projection.
    internal int SourceLength { get; init; }
}

/// <summary>Local display only. Never resolves a citation or rewrites what will be sent.</summary>
public static class ProjectDraftSidebarPreview
{
    // Format bounds are UTF-16 code units. The SQL substr bounds using the
    // same numbers count Unicode scalar characters, and can transfer at most
    // twice as many UTF-16 code units for well-formed supplementary text.
    internal const int MaximumInput = 16_384;
    // Only a leading citation likely to contribute to the 96-grapheme row
    // receives longer lookahead. Its percent-encoded text can be much larger
    // than the same valid decoded quotation (notably non-ASCII text).
    internal const int CitationProbe = 1_024;
    internal const int MaximumCitationInput = 120_000;
    private const int MaximumPreview = 96;
    internal const string Citation = "[Assistant quote](t3-citation://v1/";
    private static readonly Encoding StrictUtf8 = new UTF8Encoding(false, true);

    public static string Format(string body, string unreadableQuoteLabel = "Assistant quote")
    {
        if (body.Length == 0) return "";
        var input = body.AsSpan(0, Math.Min(body.Length, MaximumInput));
        var markerAtStart = input[..Math.Min(input.Length, CitationProbe)].IndexOf(Citation, StringComparison.Ordinal);
        // Keep ordinary text and complete short citations at the previous
        // bound. Only inspect farther when the leading exact marker's closing
        // delimiter is outside that window. Never decode a clipped URI.
        if (markerAtStart >= 0 && input[markerAtStart..].IndexOf(')') < 0)
            input = body.AsSpan(0, Math.Min(body.Length, MaximumCitationInput));
        var text = new StringBuilder();
        while (!input.IsEmpty)
        {
            var marker = input.IndexOf(Citation, StringComparison.Ordinal);
            if (marker < 0)
            {
                text.Append(input);
                break;
            }
            text.Append(input[..marker]);
            input = input[(marker + Citation.Length)..];
            var end = input.IndexOf(')');
            if (end < 0)
            {
                text.Append(unreadableQuoteLabel);
                break;
            }
            text.Append(ReadQuote(input[..end]) ?? unreadableQuoteLabel);
            input = input[(end + 1)..];
        }

        var visible = new StringBuilder();
        var needsSpace = false;
        foreach (var rune in text.ToString().EnumerateRunes())
        {
            if (Rune.IsWhiteSpace(rune))
            {
                needsSpace = visible.Length > 0;
                continue;
            }
            var category = Rune.GetUnicodeCategory(rune);
            if (category == UnicodeCategory.Control || category == UnicodeCategory.Format && rune.Value != 0x200D) continue;
            if (needsSpace) { visible.Append(' '); needsSpace = false; }
            visible.Append(rune.ToString());
        }
        var plain = visible.ToString();
        var parts = StringInfo.GetTextElementEnumerator(plain);
        for (var count = 0; parts.MoveNext(); ++count)
            if (count == MaximumPreview) return plain[..parts.ElementIndex].TrimEnd() + "…";
        return plain;
    }

    private static string? ReadQuote(ReadOnlySpan<char> href)
    {
        var queryAt = href.IndexOf('?');
        if (queryAt <= 0 || href.Contains('#')) return null;
        var segments = href[..queryAt].ToString().Split('/');
        if (segments.Length != 3 || segments.Any(segment => Decode(segment, form: false, 4096) is not { Length: > 0 }))
            return null;
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var pair in href[(queryAt + 1)..].ToString().Split('&'))
        {
            var equal = pair.IndexOf('=');
            if (equal <= 0) return null;
            var name = pair[..equal];
            var max = name switch
            {
                "text" or "comment" => 8_000,
                "prefix" or "suffix" => 32,
                "start" or "end" => 16,
                _ => 0
            };
            if (max == 0 || Decode(pair.AsSpan(equal + 1), form: true, max) is not { } value || !values.TryAdd(name, value))
                return null;
        }
        if (!values.TryGetValue("text", out var excerpt) || string.IsNullOrWhiteSpace(excerpt) ||
            !values.TryGetValue("start", out var start) || !TryOffset(start, out var from) ||
            !values.TryGetValue("end", out var end) || !TryOffset(end, out var to) || to <= from ||
            !values.ContainsKey("prefix") || !values.ContainsKey("suffix")) return null;
        return values.TryGetValue("comment", out var comment) ? $"{excerpt}\nComment: {comment}" : excerpt;

        static bool TryOffset(string value, out long offset)
        {
            offset = 0;
            return value.Length > 0 && value.All(char.IsAsciiDigit) &&
                long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out offset) && offset <= 9_007_199_254_740_991L;
        }
    }

    private static string? Decode(ReadOnlySpan<char> source, bool form, int max)
    {
        var bytes = new byte[source.Length];
        var written = 0;
        for (var i = 0; i < source.Length; i++)
        {
            var ch = source[i];
            if (ch == '%')
            {
                if (i > source.Length - 3) return null;
                var high = Hex(source[i + 1]);
                var low = Hex(source[i + 2]);
                if (high < 0 || low < 0) return null;
                bytes[written++] = (byte)(high * 16 + low);
                i += 2;
            }
            else if (ch is <= ' ' or >= '\x7f') return null;
            else bytes[written++] = (byte)(form && ch == '+' ? ' ' : ch);
        }
        try
        {
            var value = StrictUtf8.GetString(bytes, 0, written);
            return value.Length <= max ? value : null;
        }
        catch (DecoderFallbackException) { return null; }

        static int Hex(char hex) => hex switch
        {
            >= '0' and <= '9' => hex - '0',
            >= 'A' and <= 'F' => 10 + hex - 'A',
            >= 'a' and <= 'f' => 10 + hex - 'a',
            _ => -1
        };
    }
}
