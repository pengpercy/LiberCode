using System.Text;

namespace LiberCode.Core.Orchestration;

/// <summary>Projects a sent prompt into a bubble without changing its transcript, recall or provider text.</summary>
public static class UserMessagePresentation
{
    private const int MinimapLimit = 180;
    private const int CitationPreviewSourceLimit = 8192;
    private const string CitationMarkerStart = "[Assistant quote](t3-citation:";

    /// <summary>Bounded minimap text: use authored labels and literal quote text without following destinations.</summary>
    public static string MinimapText(string text)
    {
        var discoveryLength = Math.Min(text.Length, MinimapLimit + CitationMarkerStart.Length - 1);
        if (!text.AsSpan(0, discoveryLength).Contains(CitationMarkerStart, StringComparison.Ordinal))
            return LiteralMinimapText(text);

        var limit = Math.Min(text.Length, CitationPreviewSourceLimit);
        if (limit < text.Length && char.IsHighSurrogate(text[limit - 1])) limit--;
        var source = text[..limit];
        var output = new StringBuilder(MinimapLimit);
        var sawCitation = false;
        var clipped = limit != text.Length;
        var visibleUnits = 0;
        var pendingSpace = false;
        for (var index = 0; index < source.Length;)
        {
            var appendedAt = output.Length;
            if (TranscriptMarkdown.TryReadInlineCode(source, index, out _, out var codeEnd))
            {
                output.Append(source.AsSpan(index, codeEnd - index));
                index = codeEnd;
            }
            else if ((index == 0 || source[index - 1] != '!') &&
                source.AsSpan(index).StartsWith(CitationMarkerStart, StringComparison.Ordinal) &&
                !EscapedAt(source, index) && (sawCitation || index < MinimapLimit))
            {
                sawCitation = true;
                if (!TranscriptMarkdown.TryReadInlineLink(source, index, out var citation))
                {
                    // Do not leak the destination of an incomplete preview token.
                    output.Append("Assistant quote");
                    clipped = true;
                    break;
                }
                output.Append(AssistantQuoteLink.ParseHref(citation.Destination)?.Selector.Text ?? citation.Label);
                index = citation.End;
            }
            else if (TranscriptMarkdown.TryReadInlineLink(source, index, out var link) &&
                     (index == 0 || source[index - 1] != '!'))
            {
                output.Append(link.Label.Length == 0 ? source.AsSpan(index, link.End - index) : link.Label.AsSpan());
                index = link.End;
            }
            else output.Append(source[index++]);

            if (!sawCitation && index >= MinimapLimit) return LiteralMinimapText(text);
            for (var cursor = appendedAt; cursor < output.Length && visibleUnits <= MinimapLimit; cursor++)
            {
                if (char.IsWhiteSpace(output[cursor]))
                {
                    pendingSpace = visibleUnits > 0;
                    continue;
                }
                visibleUnits += pendingSpace ? 2 : 1;
                pendingSpace = false;
            }
            if (sawCitation && visibleUnits > MinimapLimit) break;
        }

        if (!sawCitation) return LiteralMinimapText(text);
        var preview = CollapseWhitespace(output.ToString());
        var end = Math.Min(preview.Length, MinimapLimit);
        if (end < preview.Length && char.IsHighSurrogate(preview[end - 1])) end--;
        return preview[..end] + (clipped || end < preview.Length ? "…" : "");
    }

    private static bool EscapedAt(string source, int index)
    {
        var escapes = 0;
        while (index > 0 && source[--index] == '\\') escapes++;
        return escapes % 2 != 0;
    }

    private static string CollapseWhitespace(string value) =>
        string.Join(' ', value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    private static string LiteralMinimapText(string text)
    {
        var end = Math.Min(text.Length, MinimapLimit);
        if (end < text.Length && char.IsHighSurrogate(text[end - 1])) end--;
        var preview = text[..end];
        if (preview.Contains('['))
        {
            var plain = new StringBuilder(preview.Length);
            for (var i = 0; i < preview.Length;)
            {
                if (TranscriptMarkdown.TryReadInlineCode(preview, i, out _, out var codeEnd))
                {
                    plain.Append(preview.AsSpan(i, codeEnd - i));
                    i = codeEnd;
                }
                else if (TranscriptMarkdown.TryReadInlineLink(preview, i, out var link) &&
                         (i == 0 || preview[i - 1] != '!'))
                {
                    plain.Append(link.Label.Length == 0 ? preview.AsSpan(i, link.End - i) : link.Label.AsSpan());
                    i = link.End;
                }
                else plain.Append(preview[i++]);
            }
            preview = plain.ToString();
        }

        return CollapseWhitespace(preview) +
            (end < text.Length ? "…" : "");
    }

    /// <summary>A collapsed sender row must not expose the message's subsequent paragraphs.</summary>
    public static string FirstLinePreview(string text)
    {
        var line = text.AsSpan().TrimStart();
        // Keep one extra code unit for the literal preview to detect clipping.
        line = line[..Math.Min(line.Length, 181)];
        var end = line.IndexOfAny("\r\n\u0085\u2028\u2029");
        if (end >= 0) line = line[..end];
        return LiteralMinimapText(line.ToString());
    }

    public static string WithoutTrailingBlankLines(string text)
    {
        // Only remove the suffix beginning at a line break followed by whitespace.
        // Keep indentation, embedded blank lines, and spaces on the last content line.
        var lastContent = text.AsSpan().TrimEnd().Length;
        for (var index = lastContent; index < text.Length; index++)
            if (text[index] is '\r' or '\n' or '\u0085' or '\u2028' or '\u2029')
                return lastContent == 0 ? "" : text[..index];
        return text;
    }
}
