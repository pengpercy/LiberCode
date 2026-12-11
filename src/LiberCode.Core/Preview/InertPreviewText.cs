using System.Globalization;
using System.Net;
using System.Text;

namespace LiberCode.Core.Preview;

/// <summary>Only for the native plain-text snapshot of an already admitted, size-bounded response.</summary>
internal static class InertPreviewText
{
    private const int MaximumDisplayedCharacters = 16 * 1024;
    private const int MaximumHiddenDepth = 64;

    internal static string Extract(string input, bool html) => Format(html ? ExtractMarkupText(input) : input);

    private static string ExtractMarkupText(string source)
    {
        var output = new StringBuilder();
        var hidden = new Stack<string>();
        for (var index = 0; index < source.Length;)
        {
            if (hidden.TryPeek(out var current) && current is "script" or "style" or "iframe")
            {
                // Raw-text contents do not contain markup; only the exact
                // closing tag with a delimiter ends a hidden block.
                if (!SkipRawRegion(source, ref index, current)) break;
                hidden.Pop();
                continue;
            }

            if (source[index] != '<' || index + 1 == source.Length || !CanBeginTag(source[index + 1]))
            {
                if (hidden.Count == 0) output.Append(source[index]);
                index++;
                continue;
            }
            if (source.AsSpan(index).StartsWith("<!--", StringComparison.Ordinal))
            {
                var end = source.IndexOf("-->", index + 4, StringComparison.Ordinal);
                if (end < 0) break;
                index = end + 3;
                continue;
            }
            var close = FindTagEnd(source, index + 1);
            if (close < 0) break;
            var start = index + 1;
            var closing = source[start] == '/';
            if (closing) start++;
            var nameEnd = start;
            while (nameEnd < close && !char.IsWhiteSpace(source[nameEnd]) && source[nameEnd] != '/') nameEnd++;
            var name = source[start..nameEnd].ToLowerInvariant();
            index = close + 1;

            if (!closing && name is "script" or "style" or "template" or "svg" or "iframe")
            {
                // Foreign-content svg can be empty. HTML raw-text elements
                // still need a closing tag even if a slash is written.
                if (name == "svg" && source[close - 1] == '/') continue;
                if (hidden.Count == MaximumHiddenDepth) break;
                hidden.Push(name);
                continue;
            }
            if (hidden.Count > 0)
            {
                if (closing && name == current) hidden.Pop();
                continue;
            }
            if (name is "title" or "p" or "div" or "br" or "li" or "header" or "main" or "section" or
                "tr" or "h1" or "h2" or "h3" or "h4" or "h5" or "h6")
                output.Append('\n');
            else if (name is "td" or "th") output.Append(' ');
        }
        // Decode once after separation; entity-generated characters are
        // native text, never fed back into a markup parser or link handler.
        return WebUtility.HtmlDecode(output.ToString());
    }

    private static bool CanBeginTag(char ch) => char.IsAsciiLetter(ch) || ch is '/' or '!' or '?';

    private static bool SkipRawRegion(string source, ref int index, string name)
    {
        while (index < source.Length)
        {
            var start = source.IndexOf('<', index);
            if (start < 0) return false;
            index = start + 1;
            var raw = source.AsSpan(index);
            if (raw.Length <= name.Length + 1 || raw[0] != '/' ||
                !raw[1..].StartsWith(name, StringComparison.OrdinalIgnoreCase)) continue;
            var delimiter = raw[name.Length + 1];
            if (delimiter != '>' && delimiter != '/' && !char.IsWhiteSpace(delimiter)) continue;
            var close = FindTagEnd(source, index + name.Length + 1);
            if (close < 0) return false;
            index = close + 1;
            return true;
        }
        return false;
    }

    private static int FindTagEnd(string source, int start)
    {
        var quote = '\0';
        for (var scan = start; scan < source.Length; scan++)
        {
            var ch = source[scan];
            if (quote != '\0')
            {
                if (ch == quote) quote = '\0';
            }
            else if (ch is '\'' or '"') quote = ch;
            else if (ch == '>') return scan;
        }
        return -1;
    }

    private static string Format(string input)
    {
        var output = new StringBuilder();
        var spaces = false;
        var newlines = 0;
        Span<char> encoded = stackalloc char[2];
        foreach (var rune in input.EnumerateRunes())
        {
            if (rune.Value == '\n') { newlines = Math.Min(2, newlines + 1); continue; }
            if (rune.Value is ' ' or '\t' or '\r') { spaces = true; continue; }
            if (Rune.GetUnicodeCategory(rune) is UnicodeCategory.Control or UnicodeCategory.Format) continue;
            var separatorLength = output.Length == 0 ? 0 : newlines > 0 ? newlines : spaces ? 1 : 0;
            if (output.Length + separatorLength + rune.Utf16SequenceLength > MaximumDisplayedCharacters)
            {
                // Mark actual clipping without widening the budget or cutting a surrogate pair.
                if (output.Length == MaximumDisplayedCharacters)
                    output.Length -= char.IsLowSurrogate(output[^1]) ? 2 : 1;
                output.Append('…');
                break;
            }
            if (separatorLength > 0) output.Append(newlines > 0 ? '\n' : ' ', separatorLength);
            newlines = 0;
            spaces = false;
            var length = rune.EncodeToUtf16(encoded);
            output.Append(encoded[..length]);
        }
        return output.ToString();
    }
}
