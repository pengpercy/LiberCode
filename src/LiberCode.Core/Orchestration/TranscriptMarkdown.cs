using LiberCode.Contracts;

namespace LiberCode.Core.Orchestration;

/// <summary>Structural rules shared by transcript rendering and search.</summary>
public static partial class TranscriptMarkdown
{
    public static string[] SplitLines(string source) =>
        source.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').Split('\n');

    public readonly record struct CodeFence(char Marker, int Count, int Indent, string Language);

    public static CodeFence? ReadFence(ReadOnlySpan<char> line)
    {
        var indent = 0;
        while (indent < line.Length && line[indent] == ' ') indent++;
        if (indent > 3 || indent == line.Length || line[indent] is not ('`' or '~')) return null;

        var marker = line[indent];
        var end = indent;
        while (end < line.Length && line[end] == marker) end++;
        var info = line[end..].Trim();
        if (end - indent < 3 || marker == '`' && info.Contains('`')) return null;

        var languageLength = 0;
        while (languageLength < info.Length && !char.IsWhiteSpace(info[languageLength])) languageLength++;
        return new(marker, end - indent, indent, info[..languageLength].ToString());
    }

    /// <summary>Reads an open or completed fence without treating streamed decoration as its closing line.</summary>
    public static string ReadFenceBody(string[] lines, CodeFence fence, ref int index)
    {
        var text = new System.Text.StringBuilder();
        var hasLine = false;
        while (++index < lines.Length)
        {
            var line = lines[index];
            // SplitLines exposes a final empty slot for a source ending in LF.
            // That is a delimiter, not another blank code line.
            if (index == lines.Length - 1 && line.Length == 0) break;

            if (IsClosingFence(line, fence)) break;

            var remove = 0;
            while (remove < fence.Indent && remove < line.Length && line[remove] == ' ') remove++;
            if (hasLine) text.Append('\n');
            text.Append(line.AsSpan(remove));
            hasLine = true;
        }
        if (index < lines.Length) index++;
        return text.ToString();
    }

    public static bool IsClosingFence(ReadOnlySpan<char> line, CodeFence fence)
    {
        var candidate = line.TrimStart(' ');
        if (line.Length - candidate.Length > 3 || candidate.Length < fence.Count || candidate[0] != fence.Marker)
            return false;
        var end = 0;
        while (end < candidate.Length && candidate[end] == fence.Marker) end++;
        return end >= fence.Count && candidate[end..].Trim(" \t").IsEmpty;
    }

    public static bool TryReadInlineCode(string text, int start, out string code, out int end)
    {
        code = "";
        end = start;
        if (text[start] != '`' || start > 0 && text[start - 1] == '`') return false;
        var body = start;
        while (body < text.Length && text[body] == '`') body++;
        var width = body - start;
        for (var i = body; i < text.Length;)
        {
            var tick = text.IndexOf('`', i);
            if (tick < 0) break;
            i = tick;
            while (i < text.Length && text[i] == '`') i++;
            if (i - tick != width) continue;
            code = text[body..tick].Replace('\n', ' ');
            if (code.Length >= 2 && code[0] == ' ' && code[^1] == ' ' && code.Any(c => c != ' '))
                code = code[1..^1];
            end = i;
            return true;
        }
        return false;
    }

    public static int HeadingLevel(string line)
    {
        var count = line.TakeWhile(character => character == '#').Count();
        return count is > 0 and <= 6 && line.Length > count && line[count] == ' ' ? count : 0;
    }

    public static bool IsTableStart(string[] lines, int index) => index + 1 < lines.Length &&
        lines[index].Contains('|') && SplitCells(lines[index]) is { Length: > 0 } headings &&
        SplitCells(lines[index + 1]) is { Length: > 0 } separators &&
        headings.Length == separators.Length && separators.All(cell => cell.Trim(':') is { Length: >= 3 } dashes && dashes.All(c => c == '-'));

    public static string[] SplitCells(string source)
    {
        var cells = new List<string>();
        var cell = new System.Text.StringBuilder();
        var code = false;
        var line = source.Trim();
        for (var index = 0; index < line.Length; index++)
        {
            var character = line[index];
            if (character == '\\' && index + 1 < line.Length && line[index + 1] == '|')
                cell.Append(line[++index]);
            else if (character == '|' && !code)
            {
                if (index != 0)
                    cells.Add(cell.ToString().Trim());
                cell.Clear();
            }
            else
            {
                if (character == '`')
                    code = !code;
                cell.Append(character);
            }
        }
        if (line.Length > 0 && (line[^1] != '|' || cell.Length > 0))
            cells.Add(cell.ToString().Trim());
        return cells.ToArray();
    }

    public static (int Indent, int? Number, string Text)? ListMarker(string line)
    {
        var trimmed = line.TrimStart();
        var indent = line.Length - trimmed.Length;
        if (trimmed.Length < 3)
            return null;
        if ((trimmed[0] is '-' or '*' or '+') && trimmed[1] == ' ')
            return (indent, null, trimmed[2..]);
        var digits = trimmed.TakeWhile(char.IsAsciiDigit).Count();
        return digits > 0 && trimmed.Length > digits + 1 && trimmed[digits] is '.' or ')' && trimmed[digits + 1] == ' '
            && int.TryParse(trimmed.AsSpan(0, digits), out var number)
            ? (indent, number, trimmed[(digits + 2)..]) : null;
    }

    public static InlineFileReference? ResolveFileReference(string href, IReadOnlyList<InlineFileReference>? files)
    {
        var colon = href.LastIndexOf(':');
        var hasLine = colon > 0 && int.TryParse(href.AsSpan(colon + 1), out _);
        var path = hasLine ? href[..colon] : href;
        var file = files?.FirstOrDefault(item => item.FullPath == path || item.FileName == path);
        return file is not null && hasLine ? file with { LineRange = "L" + href[(colon + 1)..] } : file;
    }

    public static string FileReferenceLabel(InlineFileReference file)
    {
        var range = file.LineRange?.TrimStart('L');
        return string.IsNullOrEmpty(range) ? file.FileName : $"{file.FileName}:{range}";
    }

    public static bool TryReadStandaloneImage(string trimmedLine, out string alt, out string target)
    {
        if (TryReadInlineImage(trimmedLine, 0, out alt, out target, out var end) && end == trimmedLine.Length)
            return true;
        alt = "";
        target = "";
        return false;
    }

    public static bool TryReadInlineImage(string text, int start, out string alt, out string target, out int end)
    {
        alt = "";
        target = "";
        end = start;
        if (start + 4 >= text.Length || text[start] != '!' || text[start + 1] != '[') return false;
        var labelEnd = text.IndexOf("](", start + 2, StringComparison.Ordinal);
        if (labelEnd < 0) return false;
        var destStart = labelEnd + 2;
        var linkEnd = FindLinkDestinationEnd(text, destStart);
        if (linkEnd <= destStart) return false;
        alt = text[(start + 2)..labelEnd];
        target = text[destStart..linkEnd].Trim();
        if (target.Length == 0) return false;
        end = linkEnd + 1;
        return true;
    }

    private static int FindLinkDestinationEnd(string text, int start)
    {
        var depth = 0;
        var angle = start < text.Length && text[start] == '<';
        for (var i = start; i < text.Length; i++)
        {
            var ch = text[i];
            if (ch is '\r' or '\n') return -1;
            if (angle)
            {
                if (ch == '>') angle = false;
                continue;
            }
            if (ch == '\\' && i + 1 < text.Length) { i++; continue; }
            if (ch == '(') depth++;
            else if (ch == ')')
            {
                if (depth == 0) return i;
                depth--;
            }
        }
        return -1;
    }

}
