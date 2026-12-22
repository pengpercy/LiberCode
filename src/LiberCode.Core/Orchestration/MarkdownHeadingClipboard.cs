using System.Text;

namespace LiberCode.Core.Orchestration;

public static class MarkdownHeadingClipboard
{
    public static string? Format(int level, string? selected)
    {
        if (level is < 1 or > 6 || selected is not { Length: > 0 and <= 16_384 }) return null;
        var text = selected.AsSpan().Trim();
        if (text.IsEmpty) return null;
        var singleLine = new StringBuilder(text.Length);
        for (var i = 0; i < text.Length; i++)
        {
            var ch = text[i];
            if (ch is '\r' or '\n' or '\u2028' or '\u2029')
            {
                while (singleLine.Length > 0 && singleLine[^1] is ' ' or '\t') singleLine.Length--;
                if (singleLine.Length > 0) singleLine.Append(' ');
                while (i + 1 < text.Length && text[i + 1] is ' ' or '\t' or '\r' or '\n' or '\u2028' or '\u2029') i++;
            }
            else if (char.IsControl(ch) && ch != '\t') return null;
            else singleLine.Append(ch);
        }
        if (singleLine.Length == 0) return null;

        var suffix = singleLine.Length;
        while (suffix > 0 && singleLine[suffix - 1] == '#') suffix--;
        var escapeSuffix = suffix < singleLine.Length && (suffix == 0 || singleLine[suffix - 1] is ' ' or '\t');
        var markdown = new StringBuilder(singleLine.Length + level + 1).Append('#', level).Append(' ');
        for (var i = 0; i < singleLine.Length; i++)
        {
            var ch = singleLine[i];
            if ((escapeSuffix && i == suffix) || ch is '\\' or '`' or '[' or ']' or '*' or '_' or '~' or '<' or '&')
                markdown.Append('\\');
            markdown.Append(ch);
        }
        return markdown.ToString();
    }
}
