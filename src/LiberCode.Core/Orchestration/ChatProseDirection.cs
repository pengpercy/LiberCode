using System.Buffers;
using System.Text;

namespace LiberCode.Core.Orchestration;

public enum ProseDirection { LeftToRight, RightToLeft }

/// <summary>Resolves the reading direction of authored plain prose, not the surrounding surface.</summary>
public static class ChatProseDirection
{
    public static ProseDirection? Resolve(string? text)
    {
        if (string.IsNullOrEmpty(text)) return null;
        var words = new Vote();
        var sentence = new Vote();
        var sentences = new Vote();
        var hasWordDirection = false;

        for (var index = 0; index < text.Length;)
        {
            var ch = text[index];
            if (IsProseSpace(ch))
            {
                var start = index;
                var hasLineFeed = false;
                do
                {
                    if (text[index] == '\n') hasLineFeed = true;
                    index++;
                }
                while (index < text.Length && IsProseSpace(text[index]));

                if (hasLineFeed || start > 0 && IsSentenceEnd(text[start - 1]) && !EndsAbbreviation(text, start))
                {
                    sentences.Add(sentence.Majority);
                    sentence = default;
                }
                hasWordDirection = false;
                continue;
            }
            if (ch is '\u2013' or '\u2014')
            {
                hasWordDirection = false;
                index++;
                continue;
            }
            if (hasWordDirection)
            {
                index++;
                continue;
            }
            if (Rune.DecodeFromUtf16(text.AsSpan(index), out var rune, out var consumed) != OperationStatus.Done)
            {
                // A malformed UTF-16 unit is not a letter.
                index++;
                continue;
            }
            index += consumed;
            if (!Rune.IsLetter(rune)) continue;
            var direction = IsRtlBlock(rune.Value) ? ProseDirection.RightToLeft : ProseDirection.LeftToRight;
            sentence.Add(direction);
            words.Add(direction);
            hasWordDirection = true;
        }

        sentences.Add(sentence.Majority);
        // On a sentence tie use the whole-text word vote and then its first word.
        return sentences.IsTied ? words.Majority : sentences.Majority;
    }

    // ECMAScript whitespace (unlike .NET, includes FEFF but not 0085), plus ZWSP.
    private static bool IsProseSpace(char ch) =>
        ch is >= '\u0009' and <= '\u000D' or '\u0020' or '\u00A0' or '\u1680' or
            >= '\u2000' and <= '\u200A' or '\u200B' or '\u2028' or '\u2029' or '\u202F' or '\u205F' or '\u3000' or '\uFEFF';

    private static bool IsSentenceEnd(char ch) => ch is '.' or '!' or '?' or '\u061F' or '\uFF0E' or '\uFF01' or '\uFF1F';

    private static bool EndsAbbreviation(string text, int end)
    {
        if (end < 4 || text[end - 1] is not ('.' or '\uFF0E') || text[end - 3] is not ('.' or '\uFF0E') ||
            end > 4 && IsAsciiWord(text[end - 5])) return false;
        return text[end - 4] is 'e' or 'E' && text[end - 2] is 'g' or 'G' ||
            text[end - 4] is 'i' or 'I' && text[end - 2] is 'e' or 'E';
    }

    private static bool IsAsciiWord(char ch) => char.IsAsciiLetterOrDigit(ch) || ch == '_';

    private static bool IsRtlBlock(int scalar) =>
        scalar is >= 0x0590 and <= 0x08ff or >= 0xfb1d and <= 0xfdff or >= 0xfe70 and <= 0xfefc or
            >= 0x10800 and <= 0x10fff or >= 0x1e800 and <= 0x1efff;

    private struct Vote
    {
        private int _rtl;
        private int _ltr;
        private ProseDirection? _first;

        public bool IsTied => _rtl == _ltr;
        public ProseDirection? Majority => IsTied ? _first :
            _rtl > _ltr ? ProseDirection.RightToLeft : ProseDirection.LeftToRight;

        public void Add(ProseDirection? direction)
        {
            if (direction is null) return;
            _first ??= direction;
            if (direction == ProseDirection.RightToLeft) _rtl++;
            else _ltr++;
        }
    }
}
