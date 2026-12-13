using System.Text;

namespace LiberCode.Core.Orchestration;

/// <summary>Projects a sent prompt into a bubble without changing its transcript, recall or provider text.</summary>
public static class UserMessagePresentation
{
    /// <summary>Bounded minimap text: use authored link labels, never resolve destinations.</summary>
    public static string MinimapText(string text)
    {
        var end = Math.Min(text.Length, 180);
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

        return string.Join(' ', preview.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)) +
            (end < text.Length ? "…" : "");
    }

    /// <summary>A collapsed sender row must not expose the message's subsequent paragraphs.</summary>
    public static string FirstLinePreview(string text)
    {
        var line = text.AsSpan().TrimStart();
        // Keep one extra code unit for MinimapText to detect a clipped preview.
        line = line[..Math.Min(line.Length, 181)];
        var end = line.IndexOfAny("\r\n\u0085\u2028\u2029");
        if (end >= 0) line = line[..end];
        return MinimapText(line.ToString());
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
