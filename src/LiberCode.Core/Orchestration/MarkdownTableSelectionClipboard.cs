using System.Text;

namespace LiberCode.Core.Orchestration;

public static class MarkdownTableSelectionClipboard
{
    public static (string Text, string Html)? SerializeRow(IReadOnlyList<string> cells, IReadOnlyList<string> separators, bool isHeader = false) =>
        SerializeRows([cells], separators, isHeader);

    public static (string Text, string Html)? SerializeCompleteTable(
        IReadOnlyList<IReadOnlyList<string>> rows, IReadOnlyList<string> separators) =>
        rows.Count >= 2 ? SerializeRows(rows, separators, isHeader: true) : null;

    // Only a physical, owned explicit blank endpoint may use this narrow grammar.
    public static (string Text, string Html)? SerializeCompleteTableWithTrailingEmptyCell(
        IReadOnlyList<IReadOnlyList<string>> rows, IReadOnlyList<string> separators) =>
        rows.Count >= 2 && rows[^1].Count >= 2 && rows[^1][^1] == ""
            ? SerializeRows(rows, separators, isHeader: true, allowTrailingEmptyCell: true) : null;

    // A complete data row with a physically witnessed literal last blank.
    // The ordinary row serializer still rejects any empty cell.
    public static (string Text, string Html)? SerializeDataRowWithTrailingEmptyCell(
        IReadOnlyList<string> cells, IReadOnlyList<string> separators) =>
        cells.Count >= 2 && cells[^1] == ""
            ? SerializeRows([cells], separators, isHeader: false, allowTrailingEmptyCell: true) : null;

    public static (string Text, string Html)? SerializeWrappedDataRows(
        IReadOnlyList<IReadOnlyList<string>> rows, IReadOnlyList<string> separators) =>
        rows.Count >= 2 && rows[0].Count > 0 && rows[0][0] == "" && rows[0][^1] != ""
            ? SerializeRows(rows, separators, isHeader: false, allowLeadingPlaceholders: true) : null;

    private static (string Text, string Html)? SerializeRows(IReadOnlyList<IReadOnlyList<string>> rows,
        IReadOnlyList<string> separators, bool isHeader, bool allowLeadingPlaceholders = false, bool allowTrailingEmptyCell = false)
    {
        if (rows.Count == 0 || rows[0].Count is < 2 or > 64 || rows.Count > 64 / rows[0].Count) return null;
        var columns = rows[0].Count;
        var lengthBudget = 32 * 1024;
        var values = new string[rows.Count][];
        var rules = new string[columns];
        for (var i = 0; i < columns; i++)
        {
            var separator = i < separators.Count ? separators[i].Trim() : "";
            rules[i] = separator.EndsWith(':') ? separator.StartsWith(':') ? ":---:" : "---:" : "---";
        }
        for (var r = 0; r < rows.Count; r++)
        {
            var source = rows[r];
            if (source.Count != columns) return null;
            var row = values[r] = new string[columns];
            var allowPlaceholder = allowLeadingPlaceholders && r == 0;
            for (var c = 0; c < columns; c++)
            {
                if (source[c] == "" && (allowPlaceholder ||
                    allowTrailingEmptyCell && r == rows.Count - 1 && c == columns - 1))
                {
                    row[c] = "";
                    continue;
                }
                allowPlaceholder = false;
                // Keep this native subset in the grammar our transcript reads
                // back exactly. Rich/ambiguous syntax takes the existing plain path.
                if (source[c] is not { Length: > 0 } cell || cell.Length > lengthBudget ||
                    cell.AsSpan().IndexOfAny(@"\`[]<>&$") >= 0 || cell.Any(char.IsControl)) return null;
                var normalized = MarkdownTableCsv.NormalizeVisibleCell(cell);
                if (!string.Equals(normalized, cell, StringComparison.Ordinal)) return null;
                lengthBudget -= cell.Length;
                row[c] = normalized;
            }
        }

        var markdown = new StringBuilder();
        for (var r = 0; r < values.Length; r++)
        {
            if (r != 0) markdown.Append('\n');
            markdown.Append("| ").AppendJoin(" | ", values[r].Select(EscapeMarkdownCell)).Append(" |");
            if (r == 0) markdown.Append("\n| ").AppendJoin(" | ", rules).Append(" |");
        }
        return (markdown.ToString(), MarkdownTableHtml.Serialize(values, rules, firstRowIsHeader: isHeader).Html);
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
