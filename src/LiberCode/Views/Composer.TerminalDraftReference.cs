using LiberCode.ViewModels;

namespace LiberCode.Views;

public partial class Composer
{
    internal bool InsertTerminalDraftReference(TerminalTab terminal, int startRow, int startColumn,
        int endRow, int endColumn, int scrollOffset)
    {
        if (DataContext is not MainWindowViewModel workspace || !IsEffectivelyEnabled ||
            !string.Equals(MessageInput.Text, workspace.ComposerText, StringComparison.Ordinal)) return false;
        var oldLength = workspace.ComposerText.Length;
        var start = Math.Min(MessageInput.SelectionStart, MessageInput.SelectionEnd);
        var end = Math.Max(MessageInput.SelectionStart, MessageInput.SelectionEnd);
        if (!workspace.InsertTerminalDraftReference(terminal, start, end, startRow, startColumn,
            endRow, endColumn, scrollOffset)) return false;
        var caret = workspace.ComposerText.Length - oldLength + end;
        caret = Math.Clamp(caret, 0, workspace.ComposerText.Length);
        MessageInput.CaretIndex = caret;
        return true;
    }
}
