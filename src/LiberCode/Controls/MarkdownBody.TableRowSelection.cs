using System.Net;
using Avalonia;
using Avalonia.Input;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Media;
using Avalonia.VisualTree;
using LiberCode.Core.Orchestration;

namespace LiberCode.Controls;

public partial class MarkdownBody
{
    internal sealed record TableSelectionCell(Grid Grid, int Row, int Column, string Separator,
        bool ExplicitTrailingBlank = false);

    private FindTextBlock? _explicitBlankEndpoint;
    private FindTextBlock? _pendingExplicitBlankEndpoint;
    private sealed record ExplicitBlankDrag(FindTextBlock Anchor, IPointer Pointer)
    {
        public bool Owns(FindTextBlock anchor, IPointer pointer) =>
            ReferenceEquals(Anchor, anchor) && ReferenceEquals(Pointer, pointer);
    }
    private ExplicitBlankDrag? _explicitBlankDrag;

    internal void BeginExplicitBlankDrag(FindTextBlock anchor, IPointer pointer, int start)
    {
        RetireExplicitBlankDrag();
        if (start != 0 || pointer.Type != PointerType.Mouse || !ReferenceEquals(pointer.Captured, anchor) ||
            _renderDirty || InertAttachment || !IsEffectivelyVisible ||
            anchor.RichTableCell is not { } origin || !IsExplicitBlankDragAnchor(anchor, origin) ||
            !ReferenceEquals(anchor.SelectionOwner, this) || !this.IsVisualAncestorOf(anchor)) return;
        _explicitBlankDrag = new(anchor, pointer);
    }

    internal void ConfirmExplicitBlankRelease(FindTextBlock anchor, int start, IPointer pointer, Point point)
    {
        if (_explicitBlankDrag is not { } drag || !drag.Owns(anchor, pointer)) return;
        var pending = _pendingExplicitBlankEndpoint;
        RetireExplicitBlankDrag();
        if (pending is null || !ReferenceEquals(pointer.Captured, anchor) ||
            _selectedBlocks is not { } range || range.First != _findBlocks.IndexOf(anchor) ||
            range.Last != _findBlocks.IndexOf(pending) ||
            !ReferenceEquals(HitExplicitTrailingBlank(anchor, start, point), pending)) return;
        _explicitBlankEndpoint = pending;
    }

    internal void LoseExplicitBlankCapture(FindTextBlock anchor, IPointer pointer)
    {
        // The normal release consumes the pending drag before base releases
        // capture. Any earlier capture loss cannot authorize its endpoint.
        if (_explicitBlankDrag?.Owns(anchor, pointer) == true) RetireExplicitBlankDrag();
    }

    private void ClearExplicitBlankEndpoints() =>
        _explicitBlankEndpoint = _pendingExplicitBlankEndpoint = null;

    private void RetireExplicitBlankDrag()
    {
        ClearExplicitBlankEndpoints();
        _explicitBlankDrag = null;
    }

    private FindTextBlock? HitExplicitTrailingBlank(FindTextBlock anchor, int start, Point point)
    {
        if (start != 0 || _renderDirty || InertAttachment || !IsEffectivelyVisible ||
            anchor.RichTableCell is not { } origin || !IsExplicitBlankDragAnchor(anchor, origin) ||
            !ReferenceEquals(anchor.SelectionOwner, this) || !this.IsVisualAncestorOf(anchor) ||
            TopLevel.GetTopLevel(this) is not { } top || this.TranslatePoint(point, top) is not { } at ||
            top.InputHitTest(at) is not Visual hit) return null;
        // A blank cell has no glyph/caret extent. Admit only a physical hit in
        // its own mounted cell, never a nearest-block estimate from the gaps.
        var block = hit switch
        {
            FindTextBlock text => text,
            Border { Child: FindTextBlock text } => text,
            _ => null
        };
        if (block is not { RichTableCell: { ExplicitTrailingBlank: true } target } ||
            !ReferenceEquals(origin.Grid, target.Grid) ||
            origin.Row > 0 && target.Row != origin.Row ||
            !OwnsExplicitTrailingBlank(block, target) ||
            _findBlocks.IndexOf(block) <= _findBlocks.IndexOf(anchor)) return null;
        return block;
    }

    // Preserve the original whole-table header anchor. The only additional
    // anchor is a nonempty first cell of the final ordinary data row.
    private bool IsExplicitBlankDragAnchor(FindTextBlock block, TableSelectionCell cell)
    {
        if (cell.Column != 0) return false;
        if (cell.Row == 0) return true;
        if (block.TextLength == 0 || !OwnsFinalDataRowCell(block, cell)) return false;

        // Ordinary and ragged final rows must not even acquire this
        // additional receipt. Check the exact existing mounted endpoint.
        var index = _findBlocks.IndexOf(block);
        var columns = cell.Grid.ColumnDefinitions.Count;
        return index >= 0 && columns <= _findBlocks.Count - index &&
            _findBlocks[index + columns - 1] is { RichTableCell: { } blank } target &&
            ReferenceEquals(cell.Grid, blank.Grid) && blank.Row == cell.Row &&
            OwnsExplicitTrailingBlank(target, blank);
    }

    private bool OwnsFinalDataRowCell(FindTextBlock block, TableSelectionCell cell) =>
        cell.Grid.ColumnDefinitions.Count is >= 2 and <= 64 &&
        cell.Row > 0 && cell.Row == cell.Grid.RowDefinitions.Count - 1 &&
        cell.Column >= 0 && cell.Column < cell.Grid.ColumnDefinitions.Count &&
        ReferenceEquals(block.SelectionOwner, this) && block.IsEffectivelyVisible &&
        this.IsVisualAncestorOf(block) && block.GetVisualParent() is Border border &&
        ReferenceEquals(border.Child, block) && ReferenceEquals(border.GetVisualParent(), cell.Grid) &&
        Grid.GetRow(border) == cell.Row && Grid.GetColumn(border) == cell.Column;

    private bool OwnsExplicitTrailingBlank(FindTextBlock block, TableSelectionCell cell) =>
        cell.ExplicitTrailingBlank && cell.Row == cell.Grid.RowDefinitions.Count - 1 &&
        cell.Column == cell.Grid.ColumnDefinitions.Count - 1 && cell.Row > 0 &&
        block.TextLength == 0 && block.Inlines is { Count: 0 } &&
        ReferenceEquals(block.SelectionOwner, this) && block.IsEffectivelyVisible &&
        this.IsVisualAncestorOf(block) && block.GetVisualParent() is Border border &&
        ReferenceEquals(border.Child, block) && ReferenceEquals(border.GetVisualParent(), cell.Grid) &&
        Grid.GetRow(border) == cell.Row && Grid.GetColumn(border) == cell.Column;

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
        var explicitTrailingBlank = false;
        for (var i = range.First; i <= lastCellIndex; i++)
        {
            var cell = _findBlocks[i];
            if (i == lastCellIndex && cell.SelectionStart == 0 && cell.SelectionEnd == 0)
            {
                if (trailingParagraph is null && ReferenceEquals(cell, _explicitBlankEndpoint) &&
                    cell.RichTableCell is { } blank && OwnsExplicitTrailingBlank(cell, blank) &&
                    cells.Count > 0 && ReferenceEquals(cells[0].Position.Grid, blank.Grid))
                {
                    cells.Add((blank, ""));
                    explicitTrailingBlank = true;
                    continue;
                }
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

            if (explicitTrailingBlank)
            {
                // The release witness admitted only the actual explicit
                // last blank. Admit the complete final data row, never a
                // guessed or partial row, another grid or a header slice.
                if (_renderDirty || skippedEmptyEndpoint || first.Column != 0 ||
                    cells.Count != first.Grid.ColumnDefinitions.Count || last.Column != cells.Count - 1 ||
                    range.Last - range.First + 1 != cells.Count ||
                    !IsExplicitBlankDragAnchor(_findBlocks[range.First], first)) return null;
                for (var i = 0; i < cells.Count; i++)
                    if (!OwnsFinalDataRowCell(_findBlocks[range.First + i], cells[i].Position)) return null;

                return MarkdownTableSelectionClipboard.SerializeDataRowWithTrailingEmptyCell(
                    cells.Select(cell => cell.Text).ToArray(),
                    cells.Select(cell => cell.Position.Separator).ToArray());
            }

            return MarkdownTableSelectionClipboard.SerializeRow(cells.Select(cell => cell.Text).ToArray(),
                cells.Select(cell => cell.Position.Separator).ToArray(), isHeader: first.Row == 0);
        }

        var rowCount = first.Grid.RowDefinitions.Count;
        var columnCount = first.Grid.ColumnDefinitions.Count;
        // A full run may start in a data row's middle column. Only the
        // unselected leading positions are padded; never read their text.
        if (!explicitTrailingBlank && !skippedEmptyEndpoint && first.Row > 0 && first.Column > 0 &&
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
        return explicitTrailingBlank
            ? MarkdownTableSelectionClipboard.SerializeCompleteTableWithTrailingEmptyCell(rows, separators)
            : MarkdownTableSelectionClipboard.SerializeCompleteTable(rows, separators);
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
