using LiberCode.Core.Composer;
using LiberCode.Core.Orchestration;

namespace LiberCode.Views;

public partial class Composer
{
    private bool TryContinueMarkdownBulletNewline()
    {
        if (!CanApplyStructuredEdit() || MessageInput.Text is not { } text ||
            MessageInput.SelectionStart != MessageInput.SelectionEnd)
            return false;
        var caret = MessageInput.CaretIndex;
        if (MarkdownBulletContinuation.NewLine(text, caret, MessageInput.NewLine) is not { } continuation ||
            (long)text.Length + continuation.Length > ComposerSubmissionValidator.ProviderTurnLimit)
            return false;

        var end = caret + continuation.Length;
        ApplyMarkdownEdit(caret, caret, continuation, end, end);
        return true;
    }
}
