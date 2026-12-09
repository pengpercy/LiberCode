namespace LiberCode.Core.Orchestration;

public static partial class TranscriptMarkdown
{
    public readonly record struct NativeMath(string Tex, bool Display, int End);

    // Bounded, same-line TeX source projection; does not evaluate TeX or load resources.
    public static bool TryReadNativeMath(string text, int start, out NativeMath math)
    {
        math = default;
        if ((uint)start >= (uint)text.Length || start + 1 == text.Length ||
            text[start] is not ('$' or '\\') || IsEscaped(text, start)) return false;
        var next = text[start + 1];
        var slash = text[start] == '\\';
        var display = next == (slash ? '[' : '$');
        if (slash && next is not ('(' or '[')) return false;
        if (!slash && start > 0 && text[start - 1] == '$') return false;
        var from = start + (slash || display ? 2 : 1);
        var limit = from + Math.Min(512, text.Length - from);
        if (from >= limit || (!slash && char.IsWhiteSpace(text[from]))) return false;
        for (var i = from; i < limit; i++)
        {
            var marker = text[i];
            if (marker is '\r' or '\n' or '\u0060') return false;
            if (marker != (slash ? '\\' : '$') || IsEscaped(text, i)) continue;
            int end;
            if (slash)
            {
                if (i + 1 >= limit || text[i + 1] != (display ? ']' : ')')) continue;
                end = i + 2;
            }
            else
            {
                end = i + 1;
                if (display)
                {
                    if (end >= limit || text[end] != '$') return false;
                    end++;
                }
                if (i == from || char.IsWhiteSpace(text[i - 1]) || (end < text.Length &&
                    (char.IsLetterOrDigit(text[end]) || text[end] is '$' or '_' or '{' or '@' or '?' or '('))) return false;
            }
            var tex = text.AsSpan(from, i - from).Trim();
            if (tex.IsEmpty || slash && display && IsNumericCitation(tex)) return false;
            math = new(tex.ToString(), display, end);
            return true;
        }
        return false;

        static bool IsNumericCitation(ReadOnlySpan<char> text)
        {
            foreach (var c in text)
                if (!char.IsAsciiDigit(c) && !char.IsWhiteSpace(c) && c != ',') return false;
            return true;
        }
    }

    public const int NativeDisplayMathLineLimit = 32;

    // A bounded, complete top-level formula. Body characters remain literal TeX; they
    // are not sent through Markdown, link, or code lexers and are never evaluated.
    public static bool TryReadNativeDisplayMath(string[] lines, int start, out string tex, out int next)
    {
        tex = "";
        next = start;
        if ((uint)start >= (uint)lines.Length) return false;
        var opening = lines[start].AsSpan().Trim();
        if ((!opening.SequenceEqual("$$") && !opening.SequenceEqual(@"\[")) ||
            lines[start].Length - lines[start].TrimStart(' ').Length > 3 ||
            lines[start].StartsWith('\t')) return false;
        var closing = opening[0] == '$' ? "$$" : @"\]";
        var size = 0;
        for (var row = start + 1; row < lines.Length && row - start <= NativeDisplayMathLineLimit; row++)
        {
            if (lines[row].AsSpan().Trim().SequenceEqual(closing))
            {
                if (row == start + 1) return false;
                tex = string.Join("\n", lines, start + 1, row - start - 1);
                if (string.IsNullOrWhiteSpace(tex))
                {
                    tex = "";
                    return false;
                }
                next = row + 1;
                return true;
            }
            if (ReadFence(lines[row]) is not null || lines[row].Length > 4096 - size) return false;
            size += lines[row].Length + 1;
        }
        return false;
    }

    public static bool TryReadMathProseEscape(string text, int start, out string token, out int end)
    {
        token = "";
        end = start;
        if ((uint)start >= (uint)text.Length || start + 1 == text.Length ||
            text[start] != '\\' || IsEscaped(text, start)) return false;
        var c = text[start + 1];
        if (c is '$' or '(' or ')' or '[' or ']') end = start + 2;
        else if (c == '\\' && start + 2 < text.Length && text[start + 2] is '(' or ')' or '[' or ']') end = start + 3;
        else return false;
        token = text[(start + 1)..end];
        return true;
    }
}
