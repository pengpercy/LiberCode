using Avalonia.Controls;
using Avalonia.Input;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;

namespace LiberCode.Views;

public partial class Composer
{
    private bool HandleThreadReferenceDrag(DragEventArgs args, bool dropping)
    {
        var session = WorkspaceSidebar.HasSessionData(args.DataTransfer);
        if (session == false) return false;
        args.Handled = true;
        args.DragEffects = DragDropEffects.None;
        InputCard.Classes.Set("attachmentDrop", false);
        if (session is null || TopLevel.GetTopLevel(this) is not MainWindow main || main.FindControl<Composer>("ChatComposer") != this ||
            main.FindControl<WorkspaceSidebar>("Sidebar") is not { } sidebar ||
            DataContext is not MainWindowViewModel owner || !Editable()) return true;

        var text = MessageInput.Text ?? "";
        var revision = _structuredEditRevision;
        var source = sidebar.ResolveRowDrop(args.DataTransfer, consume: dropping, draftOwner: owner);
        if (source is null || owner.DraftThreadReference(source) is not { } link ||
            revision != _structuredEditRevision || !Unchanged()) return true;
        if (dropping && NativeThreadLinks.ContainsDraftLocalReference(text, source.ThreadId))
        {
            // ResolveRowDrop has already validated (and on Drop consumed) this visit's grant.
            // A second authorized drag does not retitle, reselect or write the original draft.
            args.DragEffects = DragDropEffects.Move;
            return true;
        }
        var insertion = (text.Length == 0 || char.IsWhiteSpace(text[^1]) ? "" : " ") + link + " ";
        if ((long)text.Length + insertion.Length > ComposerSubmissionValidator.ProviderTurnLimit) return true;
        if (dropping)
        {
            // Focus may change the selection, but must not switch the draft or rewrite
            // its text. Appending doesn't depend on where the selection lands.
            var visit = owner.ComposerDraftVisit;
            if (!MessageInput.Focus() || visit != owner.ComposerDraftVisit || !Unchanged() ||
                owner.DraftThreadReference(source) != link) return true;
            var end = text.Length + insertion.Length;
            ApplyMarkdownEdit(text.Length, text.Length, insertion, end, end);
        }
        else InputCard.Classes.Set("attachmentDrop", true);
        args.DragEffects = DragDropEffects.Move;
        return true;

        bool Editable() => MessageInput.IsEffectivelyVisible && MessageInput.IsEffectivelyEnabled && CanApplyStructuredEdit();
        bool Unchanged() => ReferenceEquals(DataContext, owner) &&
            (MessageInput.Text ?? "") == text && owner.ComposerText == text && Editable();
    }
}
