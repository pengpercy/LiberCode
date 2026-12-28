using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;

namespace LiberCode.Views;

public partial class Composer
{
    private bool HandlePullRequestComposerDrag(DragEventArgs args, bool dropping)
    {
        var format = RightPanelTabs.PullRequestComposerDragFormat;
        if (!args.DataTransfer.Formats.Contains(format)) return false;
        var offersMove = (args.DragEffects & DragDropEffects.Move) != 0;
        args.Handled = true;
        args.DragEffects = DragDropEffects.None;
        InputCard.Classes.Set("attachmentDrop", false);
        if (!offersMove || args.DataTransfer.Formats.Count() != 1 ||
            TopLevel.GetTopLevel(this) is not MainWindow window ||
            !ReferenceEquals(window.FindControl<Composer>("ChatComposer"), this) ||
            window.FindControl<RightPanelTabs>("Inspector") is not { } inspector ||
            DataContext is not MainWindowViewModel owner)
            return true;
        string? token;
        try
        {
            if (args.DataTransfer.Items.Count() != 1) return true;
            token = args.DataTransfer.TryGetValue(format);
        }
        catch (Exception error) when (error is IOException or InvalidOperationException or NotSupportedException or
            System.Runtime.InteropServices.ExternalException)
        { return true; }
        if (owner.MatchPullRequestComposerDrag(token, window) is not { } grant) return true;

        var text = MessageInput.Text ?? "";
        var revision = _structuredEditRevision;
        var undo = _draftUndoScopeRevision;
        if (!Current()) return true;
        var insertion = (text.Length == 0 || char.IsWhiteSpace(text[^1]) ? "" : " ") +
            grant.Candidate.Markdown + " ";
        if ((long)text.Length + insertion.Length > ComposerSubmissionValidator.ProviderTurnLimit) return true;
        if (dropping)
        {
            // Consume before focus. A reentrant focus observer cannot replay
            // the same grant, even if it returns to the original conversation.
            if (!owner.TryReceivePullRequestComposerDrag(grant, window) ||
                (!MessageInput.IsFocused && !MessageInput.Focus()) || !Current() ||
                !MessageInput.IsFocused || !ReferenceEquals(window.FocusManager?.GetFocusedElement(), MessageInput))
                return true;
            var end = text.Length + insertion.Length;
            ApplyMarkdownEdit(text.Length, text.Length, insertion, end, end);
            owner.CompletePullRequestComposerDrag(grant, window, text + insertion);
        }
        else InputCard.Classes.Set("attachmentDrop", true);
        args.DragEffects = DragDropEffects.Move;
        return true;

        bool Current() => ReferenceEquals(window.DataContext, owner) && ReferenceEquals(DataContext, owner) &&
            ReferenceEquals(TopLevel.GetTopLevel(this), window) && this.IsAttachedToVisualTree() &&
            inspector.OwnsMountedPullRequestDrag(grant, window, owner) &&
            owner.OwnsPullRequestComposerDrag(grant, window) &&
            revision == _structuredEditRevision && undo == _draftUndoScopeRevision &&
            MessageInput.IsEffectivelyVisible && MessageInput.IsEffectivelyEnabled &&
            CanApplyStructuredEdit() && !ImeOwnsEditorKey(Key.None) &&
            owner.ComposerText == text && (MessageInput.Text ?? "") == text;
    }
}
