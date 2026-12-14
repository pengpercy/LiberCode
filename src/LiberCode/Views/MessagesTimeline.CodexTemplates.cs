using Avalonia.Controls;
using Avalonia.VisualTree;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;

namespace LiberCode.Views;

public partial class MessagesTimeline
{
    internal void UseCodexArtifactTemplate(MainWindowViewModel workspace, long visit, ChatTurnViewModel turn, Button action,
        TranscriptMarkdown.CodexArtifactCard template)
    {
        if (!ReferenceEquals(workspace, _workspace) || !OwnsViewport(_follow.Visit) ||
            TopLevel.GetTopLevel(this) is not MainWindow { IsActive: true } window ||
            window.OwnedWindows.Any(child => child.IsVisible) || !ReferenceEquals(TopLevel.GetTopLevel(action), window) ||
            !ReferenceEquals(action.FindAncestorOfType<MessagesTimeline>(), this) ||
            window.FindControl<Composer>("ChatComposer") is not { } editor ||
            !editor.CanTakeCodexArtifactTemplate(workspace) ||
            !workspace.TryAppendCodexArtifactTemplate(turn, visit, template)) return;

        if (window.IsActive && ReferenceEquals(workspace, _workspace) && workspace.ComposerDraftVisit == visit &&
            ReferenceEquals(editor.DataContext, workspace))
            editor.FocusEditorAtEnd();
    }
}

public partial class Composer
{
    internal bool CanTakeCodexArtifactTemplate(MainWindowViewModel workspace) =>
        ReferenceEquals(DataContext, workspace) && MessageInput.IsEffectivelyEnabled &&
        MessageInput.IsEffectivelyVisible && CanApplyStructuredEdit() && !ImeOwnsEditorKey(Avalonia.Input.Key.None) &&
        (MessageInput.Text ?? "") == workspace.ComposerText;
}
