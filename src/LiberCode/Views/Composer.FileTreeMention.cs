using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;

namespace LiberCode.Views;

public partial class Composer
{
    internal bool TryAppendFileTreeMention(MainWindow window, MainWindowViewModel owner, long visit,
        string mention, Func<bool> ownsMenu)
    {
        var context = owner.ComposerContextId;
        var text = MessageInput.Text ?? "";
        bool Current() => ownsMenu() && owner.ComposerDraftVisit == visit &&
            owner.ComposerContextId == context && context is not null &&
            ReferenceEquals(DataContext, owner) && ReferenceEquals(window.DataContext, owner) &&
            ReferenceEquals(TopLevel.GetTopLevel(this), window) &&
            ReferenceEquals(window.FindControl<Composer>("ChatComposer"), this) &&
            window.IsVisible && this.IsAttachedToVisualTree() &&
            owner.CanWriteMainConversation && !owner.IsEditingQueuedPrompt && !owner.IsBrowsingComposerHistory &&
            !owner.IsThreadFindOpen && !owner.HasProviderQuestion && !owner.HasPendingPreviewAction &&
            !owner.IsOverlayOpen && !owner.IsSettingsOpen && !owner.IsModelPickerOpen &&
            !owner.IsRightPanelMaximized && !owner.IsViewingNativeAgent &&
            MessageInput.IsEffectivelyVisible && MessageInput.IsEffectivelyEnabled &&
            CanApplyStructuredEdit() && !ImeOwnsEditorKey(Key.None) &&
            owner.ComposerText == text && (MessageInput.Text ?? "") == text;

        if (!Current()) return false;
        var insertion = (text.Length == 0 || char.IsWhiteSpace(text[^1]) ? "" : " ") + mention + " ";
        if ((long)text.Length + insertion.Length > ComposerSubmissionValidator.ProviderTurnLimit) return false;
        // Focus can cause synchronous state changes. The exact owning draft,
        // cached row and visible composer must still match before an edit.
        if (!MessageInput.Focus() || !Current()) return false;

        var end = text.Length + insertion.Length;
        ApplyMarkdownEdit(text.Length, text.Length, insertion, end, end);
        return true;
    }
}
