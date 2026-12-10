using System.Text;

namespace LiberCode.Core.Orchestration;

/// <summary>CSV for visible Markdown cells, with one logical line per cell.</summary>
public static class MarkdownTableCsv
{
    public static string Serialize(IEnumerable<IEnumerable<string>> rows) =>
        string.Join('\n', rows.Select(row => string.Join(',', row.Select(Cell))));

    private static string Cell(string value)
    {
        var text = NormalizeVisibleCell(value);
        return text.Contains(',') || text.Contains('"')
            ? "\"" + text.Replace("\"", "\"\"", StringComparison.Ordinal) + "\""
            : text;
    }

    internal static string NormalizeVisibleCell(string value)
    {
        var output = new StringBuilder(value.Length);
        var space = false;
        foreach (var character in value)
        {
            // Keep rendered line/block breaks as word separators, as in T3.
            if (char.IsWhiteSpace(character) || character == '\ufeff')
            {
                space = output.Length > 0;
                continue;
            }
            if (space) output.Append(' ');
            output.Append(character);
            space = false;
        }
        return output.ToString();
    }
}
