using LiberCode.Core.Composer;
using LiberCode.Core.Orchestration;

namespace LiberCode.Views;

public partial class Composer
{
    private bool TryJoinOrderedParagraph()
    {
        if (!HasCollapsedMessageCaret || !CanApplyStructuredEdit() || MessageInput.Text is not { } text ||
            text.Length > ComposerSubmissionValidator.ProviderTurnLimit ||
            MarkdownOrderedListIndent.JoinParagraphAtCaret(text, MessageInput.CaretIndex) is not { } edit)
            return false;
        ApplyMarkdownEdit(edit.Start, edit.End, edit.Replacement, edit.Caret, edit.Caret);
        return true;
    }

    private bool TryShiftComposerListChild(bool outdent)
    {
        if (!CanApplyStructuredEdit() || MessageInput.Text is not { } text ||
            MessageInput.SelectionStart != MessageInput.SelectionEnd || text.Length > ComposerSubmissionValidator.ProviderTurnLimit)
            return false;
        var edit = outdent ? MarkdownOrderedListIndent.OutdentFirstChild(text, MessageInput.CaretIndex)
            : MarkdownOrderedListIndent.NestFirstChild(text, MessageInput.CaretIndex);
        if (edit is null ||
            (long)text.Length - (edit.End - edit.Start) + edit.Replacement.Length > ComposerSubmissionValidator.ProviderTurnLimit)
            return false;
        ApplyMarkdownEdit(edit.Start, edit.End, edit.Replacement, edit.Caret, edit.Caret);
        return true;
    }
}
