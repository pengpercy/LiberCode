using System.Globalization;
using System.Net;
using System.Text;

namespace LiberCode.Core.Orchestration;

public sealed record NativeThreadLink(string? Environment, string ThreadId)
{
    internal string? HostedHref { get; init; }
    public bool Hosted => HostedHref is not null;
    public bool IsLocal => Environment is null or "local";
}

/// <summary>Native transcript tokens only; no URI launcher, network, or record lookup.</summary>
public static class NativeThreadLinks
{
    public const string HostedPrefix = "https://app.t3.codes/threads/";
    private const string V1 = "t3-thread://v1/";
    private const string V2 = "t3-thread://v2/";
    private const int MaxId = 512;
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    public static NativeThreadLink? Parse(string? href)
    {
        if (href is null || href.Length > V2.Length + 2 * MaxId + 1) return null;
        if (href.StartsWith(V1, StringComparison.Ordinal))
        {
            var id = href[V1.Length..];
            return ValidId(id) ? new(null, id) : null;
        }
        if (!href.StartsWith(V2, StringComparison.Ordinal)) return null;
        var slash = href.IndexOf('/', V2.Length);
        if (slash < 0) return null;
        var environment = href[V2.Length..slash];
        var thread = href[(slash + 1)..];
        return ValidId(environment) && ValidId(thread) ? new(environment, thread) : null;
    }

    // Parse the author's spelling, not a URI normalized by the web launcher.
    // Only hosted links escape the IDs themselves. Never decode that result again.
    public static NativeThreadLink? ParseHosted(string? href)
    {
        if (href is null || href.Length > HostedPrefix.Length + 2 * MaxId + 1 ||
            !href.StartsWith(HostedPrefix, StringComparison.Ordinal)) return null;
        var separator = href.IndexOf('/', HostedPrefix.Length);
        if (separator < 0 || HostedId(href[HostedPrefix.Length..separator]) is not { } environment ||
            HostedId(href[(separator + 1)..]) is not { } thread) return null;
        return new NativeThreadLink(environment, thread) { HostedHref = href };
    }

    private static string? HostedId(string segment)
    {
        if (segment.Length is 0 or > MaxId || segment[0] == '.' || segment[^1] == '.' ||
            segment.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('_' or '%' or '-' or '.'))) return null;
        var id = segment.Contains('%') ? DecodeId(segment) : segment;
        return id is not (null or "." or "..") && ValidId(id) && id.AsSpan().IndexOfAny('/', '?', '#') < 0
            ? id : null;
    }

    // A matched but malformed route is reserved as plain text, not a second
    // chance for the browser. Reuse the web tokenizer's left/right boundaries
    // so unrelated URLs (including redirects) are never parsed from the middle.
    public static bool TryReadHostedUrl(string text, int start, out NativeThreadLink? link, out int end)
    {
        end = start;
        link = null;
        if ((uint)start >= (uint)text.Length) return false;
        var angle = text[start] == '<';
        var offset = angle ? start + 1 : start;
        if (!text.AsSpan(offset).StartsWith(HostedPrefix, StringComparison.Ordinal) ||
            !ChatWebUrls.TryReadBare(text, offset, out var urlEnd, out _)) return false;
        if (angle)
        {
            if (urlEnd >= text.Length || text[urlEnd] != '>') return false;
            end = urlEnd + 1;
            if (IsEscaped(text, start)) return true;
        }
        else
        {
            end = urlEnd;
            // Do not strip a dangling query as punctuation or match the inside
            // of a malformed angle link when scanning resumes one character later.
            if (start > 0 && text[start - 1] == '<' || end < text.Length && text[end] == '?') return true;
        }
        link = ParseHosted(text[offset..urlEnd]);
        return true;
    }

    public static IReadOnlyList<string> LocalCandidates(NativeThreadLink link)
    {
        if (!link.IsLocal || !ValidId(link.ThreadId)) return [];
        if (link.Hosted) return [link.ThreadId];
        var decoded = DecodeId(link.ThreadId);
        return decoded is not null && decoded != link.ThreadId && ValidId(decoded)
            ? [link.ThreadId, decoded] : [link.ThreadId];
    }

    public static string? FormatLocal(string id, string? title = null)
    {
        if (!ValidId(id)) return null;
        return FormatLabel(V2 + "local/" + id, title);
    }

    // Converting a hosted ID into v2 would activate the custom scheme's
    // secondary percent-decoding fallback if its literal thread disappeared.
    public static string? FormatResolved(NativeThreadLink link, string id, string? title)
    {
        if (link.HostedHref is not { } href) return FormatLocal(id, title);
        return link.IsLocal && id == link.ThreadId && ParseHosted(href) == link ? FormatLabel(href, title) : null;
    }

    private static string FormatLabel(string href, string? title)
    {
        if (string.IsNullOrWhiteSpace(title)) return "<" + href + ">";
        var label = new StringBuilder();
        foreach (var character in SafeTitle(title))
        {
            if (character == (char)96 || character is '\\' or '[' or ']' or '*' or '_' or '&' or '<' or '>' or '!' or '~')
                label.Append("&#").Append(((int)character).ToString(CultureInfo.InvariantCulture)).Append(';');
            else label.Append(character);
        }
        return $"[{label}](<{href}>)";
    }

    /// <summary>Find an already displayed local thread link without resolving IDs or inspecting clipboard data.</summary>
    public static bool ContainsDraftLocalReference(string markdown, string threadId)
    {
        if (!ValidId(threadId) || markdown.Length > ComposerSubmissionValidator.ProviderTurnLimit) return false;
        var route = V2 + "local/" + threadId;
        if (!markdown.Contains(route, StringComparison.Ordinal)) return false;

        var masked = TranscriptMarkdown.MaskMarkdownFrontmatter(markdown);
        var lines = masked.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').Split('\n');
        var literal = LiteralLines(lines);
        var probes = 0;
        for (var first = 0; first < lines.Length;)
        {
            if (literal[first] || string.IsNullOrWhiteSpace(lines[first]))
            {
                first++;
                continue;
            }
            var after = first + 1;
            if (!StartsDistinctBlock(lines, first))
                while (after < lines.Length && !literal[after] && !string.IsNullOrWhiteSpace(lines[after]) &&
                    !StartsDistinctBlock(lines, after)) after++;
            var paragraph = after - first == 1 ? lines[first] : string.Join("\n", lines, first, after - first);
            first = after;
            if (!paragraph.Contains(route, StringComparison.Ordinal)) continue;
            for (var i = 0; i < paragraph.Length;)
            {
                if (paragraph[i] == '`' && (i == 0 || paragraph[i - 1] != '`'))
                {
                    // Never spend an unbounded UI turn on repeated malformed markers.
                    if (++probes > 256) return false;
                    if (TranscriptMarkdown.TryReadInlineCode(paragraph, i, out _, out var codeEnd))
                    {
                        i = codeEnd;
                        continue;
                    }
                }
                if (paragraph[i] == '[')
                {
                    if (++probes > 256) return false;
                    if (TranscriptMarkdown.TryReadInlineLink(paragraph, i, out var linked))
                    {
                        if (linked.Destination == route &&
                            (i == 0 || paragraph[i - 1] != '!' || IsEscaped(paragraph, i - 1)) &&
                            paragraph.AsSpan(i, linked.End - i).SequenceEqual(FormatLabel(route, WebUtility.HtmlDecode(linked.Label))))
                            return true;
                        i = linked.End;
                        continue;
                    }
                }
                if (paragraph[i] == '<' && TryReadAutolink(paragraph, i, out var native, out var end))
                {
                    if (native is { Environment: "local" } && native.ThreadId == threadId) return true;
                    i = end;
                }
                else i++;
            }
        }
        return false;
    }

    private static bool StartsDistinctBlock(string[] lines, int index)
    {
        var line = lines[index];
        var trimmed = line.Trim();
        return TranscriptMarkdown.HeadingLevel(trimmed) > 0 || TranscriptMarkdown.ListMarker(line) is not null ||
            TranscriptMarkdown.IsTableStart(lines, index) ||
            trimmed.Length >= 3 && trimmed[0] is '-' or '*' or '_' &&
                trimmed.Count(c => c == trimmed[0]) >= 3 && trimmed.All(c => c == trimmed[0] || c is ' ' or '\t');
    }

    public static bool TryReadAutolink(string text, int start, out NativeThreadLink? link, out int end)
    {
        link = null;
        end = start;
        if ((uint)start >= (uint)text.Length || text[start] != '<' || IsEscaped(text, start) ||
            !text.AsSpan(start + 1).StartsWith("t3-thread://", StringComparison.Ordinal)) return false;
        var close = text.IndexOf('>', start + 1, Math.Min(text.Length - start - 1, 2 * MaxId + V2.Length + 2));
        if (close < 0 || Parse(text[(start + 1)..close]) is not { } parsed) return false;
        link = parsed;
        end = close + 1;
        return true;
    }

    private static bool IsEscaped(string text, int start)
    {
        var slashes = 0;
        while (start > 0 && text[--start] == '\\') slashes++;
        return (slashes & 1) == 1;
    }

    public static string LabelText(string written)
    {
        var plain = new StringBuilder(written.Length);
        for (var index = 0; index < written.Length;)
        {
            var character = written[index];
            if (character == '\\' && index + 1 < written.Length)
            {
                var next = written[index + 1];
                if (next is '\r' or '\n')
                {
                    plain.Append(' ');
                    index += next == '\r' && index + 2 < written.Length && written[index + 2] == '\n' ? 3 : 2;
                    continue;
                }
                if (char.IsAscii(next) && char.IsPunctuation(next) || next is '+' or '=' or '<' or '>' or '~' or '$' or '^' or '|')
                {
                    // Escaped ampersands are literal even when followed by an entity name.
                    if (next == '&') plain.Append("&amp;"); else plain.Append(next);
                    index += 2;
                    continue;
                }
            }
            if (character == '!' && index + 1 < written.Length &&
                TranscriptMarkdown.TryReadInlineLink(written, index + 1, out var image))
            {
                // A written image label contributes alt text only. No attachment access.
                plain.Append(WebUtility.HtmlEncode(LabelText(image.Label)));
                index = image.End;
                continue;
            }
            if (TranscriptMarkdown.TryReadInlineCode(written, index, out var code, out var end))
            {
                plain.Append(code.Replace("&", "&amp;", StringComparison.Ordinal));
                index = end;
                continue;
            }
            if (character is '*' or '_' && FindEmphasisEnd(written, index, character) is var close && close > index)
            {
                var width = written[index + 1] == character ? 2 : 1;
                plain.Append(written, index + width, close - index - width);
                index = close + width;
                continue;
            }
            plain.Append(char.IsControl(character) ? ' ' : character);
            index++;
        }
        return SafeTitle(WebUtility.HtmlDecode(plain.ToString()));
    }

    public static string SafeTitle(string text)
    {
        if (text.Length > MaxId)
        {
            var limit = char.IsSurrogatePair(text[MaxId - 1], text[MaxId]) ? MaxId - 1 : MaxId;
            text = text[..limit];
        }
        return new string(text.Select(c =>
            char.IsControl(c) || c is '\u2028' or '\u2029' or >= '\u202A' and <= '\u202E' or >= '\u2066' and <= '\u2069' ? ' ' : c).ToArray());
    }

    private static int FindEmphasisEnd(string text, int index, char marker)
    {
        var width = index + 1 < text.Length && text[index + 1] == marker ? 2 : 1;
        var start = index + width;
        if (start >= text.Length || char.IsWhiteSpace(text[start])) return -1;
        var close = text.IndexOf(new string(marker, width), start + 1, StringComparison.Ordinal);
        return close > start && !char.IsWhiteSpace(text[close - 1]) ? close : -1;
    }

    private static bool ValidId(string id) =>
        id.Length is > 0 and <= MaxId && !id.Any(c => char.IsControl(c) || char.IsWhiteSpace(c) ||
            c is '<' or '>' or '(' or ')' or '\\' or '\u200B' or '\uFEFF' or >= '\u202A' and <= '\u202E' or >= '\u2066' and <= '\u2069');

    private static string? DecodeId(string id)
    {
        if (!id.Contains('%')) return null;
        var decoded = new StringBuilder(id.Length);
        Span<byte> bytes = stackalloc byte[MaxId / 3];
        for (var i = 0; i < id.Length;)
        {
            if (id[i] != '%') { decoded.Append(id[i++]); continue; }
            var count = 0;
            while (i < id.Length && id[i] == '%')
            {
                if (i + 2 >= id.Length || !byte.TryParse(id.AsSpan(i + 1, 2), NumberStyles.AllowHexSpecifier,
                    CultureInfo.InvariantCulture, out var part)) return null;
                bytes[count++] = part;
                i += 3;
            }
            try { decoded.Append(StrictUtf8.GetString(bytes[..count])); }
            catch (DecoderFallbackException) { return null; }
        }
        return decoded.ToString();
    }

    /// <summary>Native-link mask only. Does not change general Markdown rendering or search.</summary>
    public static bool[] LiteralLines(string[] lines)
    {
        var literal = new bool[lines.Length];
        TranscriptMarkdown.CodeFence? open = null;
        var fenceDepth = 0;
        var paragraph = false;
        var paragraphDepth = -1;
        var indentedCode = false;
        for (var index = 0; index < lines.Length; index++)
        {
            var text = lines[index].AsSpan();
            var depth = 0;
            while (text.TrimStart(" \t").StartsWith(">", StringComparison.Ordinal))
            {
                text = text.TrimStart(" \t")[1..];
                if (!text.IsEmpty && text[0] == ' ') text = text[1..];
                depth++;
            }
            if (open is { } fence)
            {
                if (depth >= fenceDepth || text.Trim().IsEmpty)
                {
                    literal[index] = true;
                    if (depth == fenceDepth && TranscriptMarkdown.IsClosingFence(text, fence)) open = null;
                    continue;
                }
                open = null;
            }
            if (paragraphDepth != depth) { paragraph = false; indentedCode = false; }
            paragraphDepth = depth;
            if (text.Trim().IsEmpty) { paragraph = false; continue; }
            if (TranscriptMarkdown.ReadFence(text) is { } current)
            {
                open = current;
                fenceDepth = depth;
                literal[index] = true;
                paragraph = false;
                continue;
            }
            if ((!paragraph || indentedCode) && text.Length > 0 && (text[0] == '\t' || text.StartsWith("    ", StringComparison.Ordinal)))
            {
                literal[index] = true;
                indentedCode = true;
                continue;
            }
            indentedCode = false;
            paragraph = true;
        }
        return literal;
    }
}
