using LiberCode.Core.Composer;
using LiberCode.Core.Orchestration;

namespace LiberCode.Views;

public partial class Composer
{
    private bool TryNestComposerOrderedChild()
    {
        if (!CanApplyStructuredEdit() || MessageInput.Text is not { } text ||
            MessageInput.SelectionStart != MessageInput.SelectionEnd ||
            MarkdownOrderedListIndent.NestFirstChild(text, MessageInput.CaretIndex) is not { } edit ||
            (long)text.Length - (edit.End - edit.Start) + edit.Replacement.Length > ComposerSubmissionValidator.ProviderTurnLimit)
            return false;
        ApplyMarkdownEdit(edit.Start, edit.End, edit.Replacement, edit.Caret, edit.Caret);
        return true;
    }
}
