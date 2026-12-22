using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Media;
using Avalonia.VisualTree;
using LiberCode.Core.Orchestration;

namespace LiberCode.Controls;

public partial class MarkdownBody
{
    internal sealed record TableSelectionCell(Grid Grid, int Row, int Column, string Separator);

    internal (string Text, string Html)? TryBuildRichTableRowSelection(FindTextBlock active)
    {
        if (_selectedBlocks is not { } range || !IsEffectivelyVisible || InertAttachment ||
            !(active.IsFocused || active.ContextMenu?.IsOpen == true) || !this.IsVisualAncestorOf(active) ||
            range.First < 0 || range.Last >= _findBlocks.Count || range.Last - range.First >= 64)
            return null;
        var index = _findBlocks.IndexOf(active);
        if (index < range.First || index > range.Last) return null;

        TableSelectionCell? previous = null;
        var text = new List<string>();
        var separators = new List<string>();
        for (var i = range.First; i <= range.Last; i++)
        {
            var cell = _findBlocks[i];
            if (i == range.Last && cell.SelectionStart == 0 && cell.SelectionEnd == 0) continue;
            if (cell.RichTableCell is not { } position || !cell.IsEffectivelyVisible ||
                !this.IsVisualAncestorOf(cell) || !position.Grid.IsVisualAncestorOf(cell) ||
                (previous is { } before && (!ReferenceEquals(before.Grid, position.Grid) ||
                    before.Row != position.Row || before.Column + 1 != position.Column)) ||
                Math.Min(cell.SelectionStart, cell.SelectionEnd) != 0 ||
                Math.Max(cell.SelectionStart, cell.SelectionEnd) != cell.TextLength || cell.TextLength == 0 ||
                (cell.Text is null && (cell.Inlines is not [Run { FontWeight: FontWeight.Normal, FontStyle: FontStyle.Normal } run] ||
                    run.TextDecorations?.Count > 0))) return null;
            text.Add(cell.VisibleMarkdownCellText());
            separators.Add(position.Separator);
            previous = position;
        }

        return MarkdownTableSelectionClipboard.SerializeRow(text, separators, isHeader: previous?.Row == 0);
    }
}

public sealed partial class FindTextBlock
{
    internal MarkdownBody.TableSelectionCell? RichTableCell { get; set; }
}
