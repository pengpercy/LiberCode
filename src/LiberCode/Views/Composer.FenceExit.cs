using LiberCode.Core.Composer;

namespace LiberCode.Views;

public partial class Composer
{
    private bool TryExitCodeFence()
    {
        if (!CanApplyStructuredEdit() || MessageInput.Text is not { } text ||
            MessageInput.SelectionStart != MessageInput.SelectionEnd ||
            MarkdownFenceExit.AtFirstBodyLine(text, MessageInput.CaretIndex) is not { } edit)
            return false;
        ApplyMarkdownEdit(edit.Start, edit.End, edit.Replacement, edit.Start, edit.Start);
        return true;
    }
}
