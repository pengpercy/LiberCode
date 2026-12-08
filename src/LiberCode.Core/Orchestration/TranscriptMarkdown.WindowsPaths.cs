// Adapted from T3 Code Markdown paths at 15a3ce8; see docs/test-parity/t3-license.txt.
using System.Text;

namespace LiberCode.Core.Orchestration;

public static partial class TranscriptMarkdown
{
    private const int MaxWindowsMarkdownWord = 4096;

    public static bool TryReadWindowsProsePath(string text, int start, out string displayed, out int end)
    {
        displayed = "";
        end = start;
        if ((uint)start >= (uint)text.Length || !char.IsAsciiLetter(text[start]) ||
            (start > 0 && (char.IsLetterOrDigit(text[start - 1]) || text[start - 1] == '_')) || text.Length - start < 3)
            return false;
        var colon = start + 1;
        var optedOut = text[colon] == '\\' && text[colon + 1] == ':';
        if (optedOut) colon++;
        if (colon + 1 >= text.Length || text[colon] != ':' || text[colon + 1] is not ('/' or '\\')) return false;
        var cursor = colon + 2;
        while (cursor < text.Length && !char.IsWhiteSpace(text[cursor]) && !char.IsControl(text[cursor]))
        {
            if (cursor - start >= MaxWindowsMarkdownWord) return false;
            cursor++;
        }
        end = cursor;
        if (!optedOut)
        {
            displayed = text[start..end];
            return true;
        }
        var word = new StringBuilder(end - start);
        word.Append(text[start]).Append(':');
        for (cursor = colon + 1; cursor < end; cursor++)
        {
            var ch = text[cursor];
            if (ch == '\\' && cursor + 1 < end && IsAsciiMarkdownPunctuation(text[cursor + 1])) ch = text[++cursor];
            word.Append(ch);
        }
        displayed = word.ToString();
        return true;
    }

    public static bool TryReadProseEmphasisEscape(string text, int start, out char value)
    {
        value = default;
        if ((uint)start >= (uint)text.Length || text.Length - start < 2 || text[start] != '\\' ||
            text[start + 1] is not ('*' or '_' or '~')) return false;
        value = text[start + 1];
        return true;
    }

    private static bool IsAsciiMarkdownPunctuation(char value) => value is >= '\u0021' and <= '\u002F' or
        >= '\u003A' and <= '\u0040' or >= '\u005B' and <= '\u0060' or >= '\u007B' and <= '\u007E';
}
