using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Controls.Documents;
using Avalonia.VisualTree;
using LiberCode.Core.Orchestration;

namespace LiberCode.Controls;

public partial class MarkdownBody
{
    internal (string Text, string Html)? TryBuildRichListSelection(FindTextBlock active)
    {
        if (!IsEffectivelyVisible || InertAttachment || !_findBlocks.Contains(active) ||
            !(active.IsFocused || active.ContextMenu?.IsOpen == true) || !this.IsVisualAncestorOf(active)) return null;
        var index = _findBlocks.IndexOf(active);
        var (first, last) = _selectedBlocks ?? (index, index);
        if (last - first >= 128) return null;
        var parts = new List<MarkdownListSelectionPiece>();
        for (var i = first; i <= last; i++)
        {
            var block = _findBlocks[i];
            if (block.SelectionStart == block.SelectionEnd && i == last) continue;
            if (!block.IsEffectivelyVisible || !this.IsVisualAncestorOf(block) ||
                Math.Min(block.SelectionStart, block.SelectionEnd) != 0 ||
                Math.Max(block.SelectionStart, block.SelectionEnd) != block.TextLength ||
                block.RichListOrdinals is null && !block.IsRichListParagraph ||
                block.Inlines is not [Run { FontWeight: FontWeight.Normal, FontStyle: FontStyle.Normal } run] ||
                run.TextDecorations?.Count > 0) return null;
            parts.Add(new(block.VisibleMarkdownCellText(), block.RichListOrdinals));
        }
        return MarkdownListSelectionClipboard.Format(parts);
    }
}

public sealed partial class FindTextBlock
{
    internal int?[]? RichListOrdinals { get; set; }
    internal bool IsRichListParagraph { get; set; }

    private (string Text, string Html)? TryGetRichListClipboard()
    {
        if (SelectionOwner is { } markdown) return markdown.TryBuildRichListSelection(this);
        if (!(IsFocused || ContextMenu?.IsOpen == true) || ChatPlainText is not { } source ||
            _inlineLabels is not null || !string.Equals(Text, source, StringComparison.Ordinal)) return null;
        return MarkdownListSelectionClipboard.FormatAuthored(source,
            Math.Min(SelectionStart, SelectionEnd), Math.Max(SelectionStart, SelectionEnd));
    }
}
