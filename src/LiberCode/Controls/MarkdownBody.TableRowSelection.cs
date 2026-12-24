using System.Net;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Media;
using Avalonia.VisualTree;
using LiberCode.Core.Orchestration;

namespace LiberCode.Controls;

public partial class MarkdownBody
{
    internal sealed record TableSelectionCell(Grid Grid, int Row, int Column, string Separator);

    internal (string Text, string Html)? TryBuildRichTableSelection(FindTextBlock active)
    {
        if (_selectedBlocks is not { } range || !IsEffectivelyVisible || InertAttachment ||
            !(active.IsFocused || active.ContextMenu?.IsOpen == true) || !this.IsVisualAncestorOf(active) ||
            range.First < 0 || range.Last >= _findBlocks.Count || range.Last - range.First >= 64)
            return null;
        var index = _findBlocks.IndexOf(active);
        if (index < range.First || index > range.Last) return null;

        // A wrapped data selection can continue into one ordinary directly
        // adjacent paragraph. Keep every existing table-only path unchanged.
        string? trailingParagraph = null;
        var lastCellIndex = range.Last;
        if (range.Last > range.First && _findBlocks[range.Last].RichTableCell is null &&
            _findBlocks[range.First].RichTableCell is { Row: > 0, Column: > 0 } startingCell &&
            TryAdjacentTableParagraph(startingCell.Grid, _findBlocks[range.Last]) is { } paragraph)
        {
            trailingParagraph = paragraph;
            lastCellIndex--;
        }

        var cells = new List<(TableSelectionCell Position, string Text)>();
        var acceptDefaultHeaderWeight = _findBlocks[range.First].RichTableCell is { Row: 0 } &&
            _findBlocks[lastCellIndex].RichTableCell is { Row: > 0 };
        var skippedEmptyEndpoint = false;
        for (var i = range.First; i <= lastCellIndex; i++)
        {
            var cell = _findBlocks[i];
            if (i == lastCellIndex && cell.SelectionStart == 0 && cell.SelectionEnd == 0)
            {
                skippedEmptyEndpoint = true;
                continue;
            }
            if (cell.RichTableCell is not { } position || !cell.IsEffectivelyVisible ||
                !this.IsVisualAncestorOf(cell) || !position.Grid.IsVisualAncestorOf(cell) ||
                (cells.Count > 0 && !ReferenceEquals(cells[0].Position.Grid, position.Grid)) ||
                Math.Min(cell.SelectionStart, cell.SelectionEnd) != 0 ||
                Math.Max(cell.SelectionStart, cell.SelectionEnd) != cell.TextLength || cell.TextLength == 0 ||
                (cell.Text is null && (cell.Inlines is not [Run { FontStyle: FontStyle.Normal } run] ||
                    run.TextDecorations?.Count > 0 || (run.FontWeight != FontWeight.Normal &&
                        !(acceptDefaultHeaderWeight && position.Row == 0 && cell.FontWeight == FontWeight.SemiBold &&
                          run.FontWeight == FontWeight.SemiBold))))) return null;
            cells.Add((position, cell.VisibleMarkdownCellText()));
        }
        if (cells.Count < 2) return null;

        var first = cells[0].Position;
        var last = cells[^1].Position;
        if (first.Row == last.Row)
        {
            if (trailingParagraph is not null) return null;
            for (var i = 0; i < cells.Count; i++)
                if (cells[i].Position.Row != first.Row || cells[i].Position.Column != first.Column + i) return null;
            return MarkdownTableSelectionClipboard.SerializeRow(cells.Select(cell => cell.Text).ToArray(),
                cells.Select(cell => cell.Position.Separator).ToArray(), isHeader: first.Row == 0);
        }

        var rowCount = first.Grid.RowDefinitions.Count;
        var columnCount = first.Grid.ColumnDefinitions.Count;
        // A full run may start in a data row's middle column. Only the
        // unselected leading positions are padded; never read their text.
        if (!skippedEmptyEndpoint && first.Row > 0 && first.Column > 0 &&
            columnCount is >= 2 and <= 64 && last.Row < rowCount && last.Column == columnCount - 1)
        {
            if (trailingParagraph is not null && last.Row != rowCount - 1) return null;
            var selectedRows = last.Row - first.Row + 1;
            if (selectedRows <= 1 || selectedRows > 64 / columnCount ||
                cells.Count != selectedRows * columnCount - first.Column) return null;
            var wrapped = new string[selectedRows][];
            for (var r = 0; r < selectedRows; r++) wrapped[r] = new string[columnCount];
            Array.Fill(wrapped[0], "", 0, first.Column);
            var align = new string[columnCount];
            for (var i = 0; i < cells.Count; i++)
            {
                var linear = first.Column + i;
                var r = linear / columnCount;
                var c = linear % columnCount;
                var selected = cells[i];
                if (selected.Position.Row != first.Row + r || selected.Position.Column != c ||
                    align[c] is { } existing && existing != selected.Position.Separator) return null;
                wrapped[r][c] = selected.Text;
                align[c] ??= selected.Position.Separator;
            }
            var serialized = MarkdownTableSelectionClipboard.SerializeWrappedDataRows(wrapped, align);
            if (trailingParagraph is null) return serialized;
            if (serialized is not { } table ||
                table.Text.Length + 2 + trailingParagraph.Length > 32 * 1024) return null;
            var html = table.Html + "<p>" + WebUtility.HtmlEncode(trailingParagraph) + "</p>";
            return html.Length <= 32 * 1024 ? (table.Text + "\n\n" + trailingParagraph, html) : null;
        }
        if (trailingParagraph is not null || skippedEmptyEndpoint || rowCount < 2 || columnCount is < 2 or > 64 ||
            rowCount > 64 / columnCount || cells.Count != rowCount * columnCount) return null;
        var rows = new string[rowCount][];
        var separators = new string[columnCount];
        for (var r = 0; r < rowCount; r++)
        {
            var row = rows[r] = new string[columnCount];
            for (var c = 0; c < columnCount; c++)
            {
                var selected = cells[r * columnCount + c];
                if (selected.Position.Row != r || selected.Position.Column != c) return null;
                row[c] = selected.Text;
                if (r == 0) separators[c] = selected.Position.Separator;
            }
        }
        return MarkdownTableSelectionClipboard.SerializeCompleteTable(rows, separators);
    }

    private string? TryAdjacentTableParagraph(Grid table, FindTextBlock paragraph)
    {
        if (_renderedBody is not { } body || !paragraph.IsRichListParagraph ||
            !paragraph.IsEffectivelyVisible || !this.IsVisualAncestorOf(paragraph) ||
            !ReferenceEquals(paragraph.SelectionOwner, this) ||
            Math.Min(paragraph.SelectionStart, paragraph.SelectionEnd) != 0 ||
            Math.Max(paragraph.SelectionStart, paragraph.SelectionEnd) != paragraph.TextLength ||
            paragraph.Inlines is not [Run { FontStyle: FontStyle.Normal, FontWeight: FontWeight.Normal } run] ||
            run.TextDecorations?.Count > 0 || run.Text is not { Length: > 0 and <= 4096 } text ||
            paragraph.TextLength != text.Length || text.Trim() != text ||
            // This deliberately narrow grammar cannot introduce a new list,
            // heading, link, markup or entity during rich paste.
            text.Any(c => !(char.IsLetterOrDigit(c) || c is ' ' or '.' or ',' or ';' or ':' or '!' or '?' or '-')) ||
            !char.IsLetter(text[0])) return null;

        var position = body.Children.IndexOf(paragraph);
        if (position <= 0 || body.Children[position - 1] is not ScrollViewer scroller ||
            !ReferenceEquals(scroller.Content, table) || !scroller.IsEffectivelyVisible ||
            !scroller.IsVisualAncestorOf(table)) return null;
        return text;
    }
}

public sealed partial class FindTextBlock
{
    internal MarkdownBody.TableSelectionCell? RichTableCell { get; set; }
}
