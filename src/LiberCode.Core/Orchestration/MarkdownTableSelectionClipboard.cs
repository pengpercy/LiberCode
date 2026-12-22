using System.Text;

namespace LiberCode.Core.Orchestration;

public static class MarkdownTableSelectionClipboard
{
    public static (string Text, string Html)? SerializeRow(IReadOnlyList<string> cells, IReadOnlyList<string> separators, bool isHeader = false)
    {
        if (cells.Count is < 2 or > 64) return null;
        var lengthBudget = 32 * 1024;
        var values = new string[cells.Count];
        var rules = new string[cells.Count];
        for (var i = 0; i < cells.Count; i++)
        {
            // Keep this native subset in the grammar our transcript can read
            // back exactly; complex syntax falls back to original plain copy.
            if (cells[i] is not { Length: > 0 } cell || cell.Length > lengthBudget ||
                cell.AsSpan().IndexOfAny(@"\`[]<>&$") >= 0 || cell.Any(char.IsControl)) return null;
            var normalized = MarkdownTableCsv.NormalizeVisibleCell(cell);
            if (!string.Equals(normalized, cell, StringComparison.Ordinal)) return null;
            lengthBudget -= cell.Length;
            values[i] = normalized;
            var separator = i < separators.Count ? separators[i].Trim() : "";
            rules[i] = separator.EndsWith(':') ? separator.StartsWith(':') ? ":---:" : "---:" : "---";
        }
        var markdown = "| " + string.Join(" | ", values.Select(EscapeMarkdownCell)) + " |\n| " +
            string.Join(" | ", rules) + " |";
        return (markdown, MarkdownTableHtml.Serialize([values], rules, firstRowIsHeader: isHeader).Html);
    }

    private static string EscapeMarkdownCell(string value)
    {
        var text = new StringBuilder(value.Length);
        foreach (var c in value)
        {
            if (c is '|' or '*' or '_' or '~') text.Append('\\');
            text.Append(c);
        }
        return text.ToString();
    }
}
