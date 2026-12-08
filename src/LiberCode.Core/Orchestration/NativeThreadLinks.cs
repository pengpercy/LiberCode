using System.Globalization;
using System.Net;
using System.Text;

namespace LiberCode.Core.Orchestration;

public sealed record NativeThreadLink(string? Environment, string ThreadId)
{
    public bool IsLocal => Environment is null or "local";
}

/// <summary>Native transcript tokens only; no URI launcher, network, or record lookup.</summary>
public static class NativeThreadLinks
{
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

    public static IReadOnlyList<string> LocalCandidates(NativeThreadLink link)
    {
        if (!link.IsLocal || !ValidId(link.ThreadId)) return [];
        var decoded = DecodeId(link.ThreadId);
        return decoded is not null && decoded != link.ThreadId && ValidId(decoded)
            ? [link.ThreadId, decoded] : [link.ThreadId];
    }

    public static string? FormatLocal(string id, string? title = null)
    {
        if (!ValidId(id)) return null;
        var href = V2 + "local/" + id;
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
