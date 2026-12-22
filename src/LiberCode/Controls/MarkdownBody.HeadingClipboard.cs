using Avalonia.Controls;
using Avalonia.VisualTree;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;

namespace LiberCode.Controls;

public sealed partial class MarkdownBody
{
    private MenuItem? HeadingMarkdownAction(FindTextBlock block, ContextMenu menu, TopLevel root, Func<bool> currentOwner)
    {
        if (block.SelectionHeadingLevel is < 1 or > 6 || root.Clipboard is not { } clipboard || ReadHeadingSelection() is not { } markdown) return null;
        var action = new MenuItem { Name = "CopyAssistantHeadingMarkdown", Header = UiText.T("复制标题为 Markdown") };
        action.Click += async (_, _) =>
        {
            if (!menu.IsOpen || !currentOwner() || ReadHeadingSelection() != markdown) return;
            menu.Close();
            if (!currentOwner() || ReadHeadingSelection() != markdown) return;
            if (!await WindowClipboardWrites.TryCopyTextAsync(root, clipboard, markdown))
                System.Diagnostics.Trace.TraceWarning("Unable to copy chat heading.");
        };
        return action;

        string? ReadHeadingSelection()
        {
            var index = _findBlocks.IndexOf(block);
            if (index < 0 || !block.IsEffectivelyVisible || !this.IsVisualAncestorOf(block) ||
                _selectedBlocks is { } range && (range.First != index || range.Last != index) ||
                Math.Min(block.SelectionStart, block.SelectionEnd) != 0 ||
                Math.Max(block.SelectionStart, block.SelectionEnd) != block.TextLength)
                return null;
            // SelectionText refuses file links, inline UI and layout placeholders.
            return MarkdownHeadingClipboard.Format(block.SelectionHeadingLevel, SelectionText(block));
        }
    }
}
