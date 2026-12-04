using LiberCode.Contracts;

namespace LiberCode.Core.Orchestration;

/// <summary>Structural rules shared by transcript rendering and search.</summary>
public static class TranscriptMarkdown
{
    public static string[] SplitLines(string source) =>
        source.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').Split('\n');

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

}
