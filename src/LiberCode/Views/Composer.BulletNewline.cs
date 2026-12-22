using LiberCode.Core.Composer;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;

namespace LiberCode.Views;

public partial class Composer
{
    private bool TryContinueMarkdownBulletNewline(bool onlyNonTaskLists = false)
    {
        if (DataContext is not MainWindowViewModel { Settings.ContinueMarkdownLists: true } ||
            !CanApplyStructuredEdit() || MessageInput.Text is not { } text ||
            MessageInput.SelectionStart != MessageInput.SelectionEnd)
            return false;
        var caret = MessageInput.CaretIndex;
        if (text.Length <= ComposerSubmissionValidator.ProviderTurnLimit &&
            ((onlyNonTaskLists ? null : MarkdownOrderedListIndent.ExitEmptyAtCaret(text, caret)) ??
             MarkdownOrderedListIndent.ContinueAtCaret(text, caret, MessageInput.NewLine,
                 continueTasks: !onlyNonTaskLists)) is { } edit)
        {
            if ((long)text.Length - (edit.End - edit.Start) + edit.Replacement.Length > ComposerSubmissionValidator.ProviderTurnLimit)
                return false;
            ApplyMarkdownEdit(edit.Start, edit.End, edit.Replacement, edit.Caret, edit.Caret);
            return true;
        }
        if (MarkdownBulletContinuation.NewLine(text, caret, MessageInput.NewLine,
                continueTasks: !onlyNonTaskLists) is not { } continuation ||
            (long)text.Length + continuation.Length > ComposerSubmissionValidator.ProviderTurnLimit)
            return false;

        var end = caret + continuation.Length;
        ApplyMarkdownEdit(caret, caret, continuation, end, end);
        return true;
    }
}
