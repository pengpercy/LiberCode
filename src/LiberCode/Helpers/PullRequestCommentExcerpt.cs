using System.Globalization;
using System.Text;
using LiberCode.Core.Orchestration;

namespace LiberCode.Helpers;

internal static class PullRequestCommentExcerpt
{
    private const int MaximumBody = 16 * 1024;
    private const int MaximumTag = 512;
    private const int MaximumExcerpt = 240;

    internal static string Create(string body)
    {
        if (body.Length is 0 or > MaximumBody) return "";
        var hasComments = body.Contains("<!--", StringComparison.Ordinal);
        if (hasComments) body = body.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        string[] lines = hasComments ? body.Split('\n') : [];
        var starts = new int[lines.Length];
        for (var row = 1; row < lines.Length; row++)
            starts[row] = starts[row - 1] + lines[row - 1].Length + 1;
        var currentRow = 0;
        var literalUntil = 0;
        var fenceUntil = 0;
        var inlineUntil = 0;
        var plain = new StringBuilder(body.Length);
        for (var i = 0; i < body.Length;)
        {
            while (currentRow + 1 < starts.Length && starts[currentRow + 1] <= i) currentRow++;
            if (hasComments && i >= fenceUntil && i >= inlineUntil)
            {
                // Discover code while consuming the source. Delimiters in a
                // removed prose comment/tag cannot protect a later comment.
                var next = currentRow;
                if (i == starts[currentRow] && TranscriptMarkdown.ReadFenceBlock(lines, ref next) is { } fence)
                {
                    fenceUntil = next < starts.Length ? starts[next] : body.Length;
                    if (fence.IsClosed) literalUntil = starts[next - 1];
                }
                else if (body[i] == '`' && !IsEscaped(body, i) &&
                    TranscriptMarkdown.TryReadInlineCode(lines[currentRow], i - starts[currentRow], out _, out var end))
                {
                    var delimiter = i;
                    while (delimiter < body.Length && body[delimiter] == '`') delimiter++;
                    inlineUntil = starts[currentRow] + end;
                    literalUntil = inlineUntil - (delimiter - i);
                }
            }

            if (body[i] == '<' && i + 1 < body.Length &&
                (char.IsAsciiLetter(body[i + 1]) || body[i + 1] is '/' or '!' or '?'))
            {
                if (body.AsSpan(i).StartsWith("<!--", StringComparison.Ordinal))
                {
                    var insideCode = i < literalUntil;
                    var limitOfComment = insideCode ? literalUntil : body.Length;
                    var end = i + 4 <= limitOfComment
                        ? body.IndexOf("-->", i + 4, limitOfComment - (i + 4), StringComparison.Ordinal) : -1;
                    if (end < 0)
                    {
                        if (!insideCode) return "";
                        // Keep the matching code delimiter and subsequent
                        // prose; its comment cannot close unfinished code text.
                        plain.Append(body.AsSpan(i, literalUntil - i).Contains('\n') ? '\n' : ' ');
                        i = literalUntil;
                        continue;
                    }
                    end += 3;
                    // Only a complete comment entirely inside known literal
                    // code survives. Summary remains inert text, never HTML.
                    if (end <= literalUntil)
                    {
                        for (var offset = i; offset < end;)
                        {
                            if (Rune.DecodeFromUtf16(body.AsSpan(offset, end - offset), out var value, out var width) !=
                                System.Buffers.OperationStatus.Done || value.Value == 0) return "";
                            offset += width;
                        }
                        plain.Append(body, i, end - i);
                    }
                    else plain.Append(' ');
                    i = end;
                    continue;
                }
                var start = i + (body[i + 1] == '/' ? 2 : 1);
                var limit = Math.Min(body.Length, i + MaximumTag);
                var nameEnd = start;
                while (nameEnd < limit && char.IsAsciiLetter(body[nameEnd])) nameEnd++;
                if (nameEnd == start || nameEnd == limit ||
                    !char.IsWhiteSpace(body[nameEnd]) && body[nameEnd] is not ('/' or '>'))
                    return "";
                var name = body[start..nameEnd].ToLowerInvariant();
                if (name is not ("a" or "img" or "strong" or "em" or "b" or "i" or "code" or
                    "br" or "p" or "div" or "blockquote" or "li" or "ul" or "ol"))
                    return "";
                var endOfTag = nameEnd;
                var quote = '\0';
                for (; endOfTag < limit; endOfTag++)
                {
                    var ch = body[endOfTag];
                    if (quote != '\0')
                    {
                        if (ch == quote) quote = '\0';
                    }
                    else if (ch is '\'' or '"') quote = ch;
                    else if (ch == '>') break;
                    else if (ch == '<') return "";
                }
                if (endOfTag == limit || quote != '\0') return "";
                if (name is "img" or "br" or "p" or "div" or "blockquote" or "li" or "ul" or "ol") plain.Append(' ');
                i = endOfTag + 1;
                continue;
            }

            if (Rune.DecodeFromUtf16(body.AsSpan(i), out var rune, out var consumed) != System.Buffers.OperationStatus.Done ||
                rune.Value == 0) return "";
            plain.Append(body, i, consumed);
            i += consumed;
        }

        var markdown = plain.ToString().TrimStart();
        var firstBreak = markdown.IndexOf('\n');
        var heading = (firstBreak < 0 ? markdown : markdown[..firstBreak]).TrimEnd();
        // A standalone leading GitHub alert marker is visual chrome, not a
        // literal code fence. Parse following inline links as plain labels.
        if (heading is "> [!NOTE]" or "> [!TIP]" or "> [!IMPORTANT]" or "> [!WARNING]" or "> [!CAUTION]")
            markdown = firstBreak < 0 ? "" : markdown[(firstBreak + 1)..];
        var visible = ThreadFind.VisibleMarkdown(markdown);
        var normalized = new StringBuilder(visible.Length);
        var space = false;
        foreach (var ch in visible)
        {
            if (char.IsWhiteSpace(ch)) { space = normalized.Length > 0; continue; }
            if (ch is >= '\u202A' and <= '\u202E' or >= '\u2066' and <= '\u2069' || char.IsControl(ch)) continue;
            if (space) normalized.Append(' ');
            normalized.Append(ch);
            space = false;
        }
        var text = normalized.ToString();
        if (text.Length <= MaximumExcerpt) return text;
        var cut = 0;
        foreach (var offset in StringInfo.ParseCombiningCharacters(text))
        {
            if (offset >= MaximumExcerpt) break;
            cut = offset;
        }
        return cut == 0 ? "" : text[..cut].TrimEnd() + "…";
    }

    private static bool IsEscaped(string text, int index)
    {
        var count = 0;
        for (var cursor = index - 1; cursor >= 0 && text[cursor] == '\\'; cursor--) count++;
        return (count & 1) != 0;
    }
}
