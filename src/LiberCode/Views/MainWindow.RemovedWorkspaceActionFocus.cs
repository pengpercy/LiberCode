using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using LiberCode.ViewModels;

namespace LiberCode.Views;

public partial class MainWindow
{
    private sealed record WorkspaceActionFocus(
        Button Source, MainWindowViewModel Workspace, bool InFiles, string Context, long Visit);

    private WorkspaceActionFocus? _workspaceActionFocus;
    private WorkspaceActionFocus? _pendingWorkspaceActionFocus;

    private void WireRemovedWorkspaceActionFocus()
    {
        AddHandler(GotFocusEvent, (_, args) =>
        {
            // Detachment/disable can transiently return focus to the window's
            // scope. A concrete newly focused control always wins immediately.
            if (ReferenceEquals(args.Source, this))
            {
                QueueRemovedWorkspaceActionFocus();
                return;
            }
            ClearRemovedWorkspaceActionFocus();
            if (args.Source is not Button { IsFocused: true } source || _workspace is not { } workspace ||
                workspace.ComposerContextId is not { } context || !CanRecoverRemovedWorkspaceActionFocus(workspace))
                return;

            var inFiles = workspace.IsRightPanelOpen && workspace.IsFilesTab &&
                source.Classes.Contains("visible-content-result") && Inspector.IsVisualAncestorOf(source);
            // Only lost command focus in the primary timeline or the Files result
            // projection participates. Menus, side chats, and editor input do not.
            if (!inFiles && !Timeline.IsVisualAncestorOf(source)) return;
            _workspaceActionFocus = new(source, workspace, inFiles, context, workspace.ComposerDraftVisit);
            source.PropertyChanged += WorkspaceActionFocusPropertyChanged;
            source.DetachedFromVisualTree += WorkspaceActionFocusDetached;
        }, RoutingStrategies.Bubble, handledEventsToo: true);

        AddHandler(PointerPressedEvent, (_, args) =>
        {
            _pendingWorkspaceActionFocus = null;
            if (_workspaceActionFocus is { Source: var source } &&
                (args.Source is not Visual target ||
                 (!ReferenceEquals(source, target) && !source.IsVisualAncestorOf(target))))
                ClearRemovedWorkspaceActionFocus();
        }, RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(KeyDownEvent, (_, _) => _pendingWorkspaceActionFocus = null,
            RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(TextInputEvent, (_, _) => _pendingWorkspaceActionFocus = null,
            RoutingStrategies.Tunnel, handledEventsToo: true);
        Deactivated += (_, _) => ClearRemovedWorkspaceActionFocus();
        DataContextChanged += (_, _) => ClearRemovedWorkspaceActionFocus();
        Closed += (_, _) => ClearRemovedWorkspaceActionFocus();
    }

    private void WorkspaceActionFocusDetached(object? sender, VisualTreeAttachmentEventArgs args) =>
        QueueRemovedWorkspaceActionFocus(detaching: true);

    private void WorkspaceActionFocusPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs args)
    {
        if (args.Property == InputElement.IsEffectivelyEnabledProperty)
            QueueRemovedWorkspaceActionFocus();
    }

    private void ClearRemovedWorkspaceActionFocus()
    {
        _pendingWorkspaceActionFocus = null;
        ReleaseWorkspaceActionFocusObservation();
    }

    private void ReleaseWorkspaceActionFocusObservation()
    {
        if (_workspaceActionFocus is not { } claim) return;
        _workspaceActionFocus = null;
        claim.Source.PropertyChanged -= WorkspaceActionFocusPropertyChanged;
        claim.Source.DetachedFromVisualTree -= WorkspaceActionFocusDetached;
    }

    private bool CanRecoverRemovedWorkspaceActionFocus(MainWindowViewModel workspace) =>
        ReferenceEquals(_workspace, workspace) && IsActive && IsEffectivelyVisible &&
        !workspace.IsOverlayOpen && !workspace.IsSettingsOpen && !workspace.IsModelPickerOpen &&
        !workspace.IsComposerMenuOpen && !workspace.IsSearchingThreads && !DetailsPopup.IsOpen &&
        !DeleteConversationOverlay.IsVisible && _conversationTitleEdit is null &&
        _commandPalette is not { IsVisible: true } && !OpenedPopups.Any(popup => popup.IsLightDismissEnabled);

    private void QueueRemovedWorkspaceActionFocus(bool detaching = false)
    {
        if (_workspaceActionFocus is not { } claim || !detaching && WorkspaceActionStillAvailable(claim.Source)) return;
        ReleaseWorkspaceActionFocusObservation();
        if (!CanRecoverRemovedWorkspaceActionFocus(claim.Workspace)) return;
        _pendingWorkspaceActionFocus = claim;
        Dispatcher.UIThread.Post(() =>
        {
            if (!ReferenceEquals(_pendingWorkspaceActionFocus, claim)) return;
            _pendingWorkspaceActionFocus = null;
            var workspace = claim.Workspace;
            var current = FocusManager?.GetFocusedElement();
            if (current is not null && !ReferenceEquals(current, claim.Source) && !ReferenceEquals(current, this) ||
                !CanRecoverRemovedWorkspaceActionFocus(workspace) || WorkspaceActionStillAvailable(claim.Source) ||
                workspace.ComposerContextId != claim.Context || workspace.ComposerDraftVisit != claim.Visit) return;

            if (claim.InFiles)
            {
                if (workspace.IsRightPanelOpen && workspace.IsFilesTab &&
                    Inspector.FindControl<TextBox>("VisibleContentQuery") is { IsEffectivelyEnabled: true,
                        IsEffectivelyVisible: true, Focusable: true } query)
                    query.Focus(NavigationMethod.Directional);
                return;
            }

            if (workspace.IsProjectDraftOpen || workspace.IsRightPanelOpen && workspace.IsRightPanelMaximized ||
                !workspace.CanWriteMainConversation || workspace.IsEditingQueuedPrompt ||
                ChatComposer.FindControl<TextBox>("MessageInput") is not { IsEffectivelyEnabled: true,
                    IsEffectivelyVisible: true, Focusable: true } editor) return;

            // Keep current parked coordinates instead of replaying a stale
            // snapshot from when the old timeline button took focus.
            var text = editor.Text;
            var caret = editor.CaretIndex;
            var first = editor.SelectionStart;
            var last = editor.SelectionEnd;
            if (!editor.Focus(NavigationMethod.Directional) || !editor.IsFocused || editor.Text != text) return;
            editor.CaretIndex = caret;
            editor.SelectionStart = first;
            editor.SelectionEnd = last;
        }, DispatcherPriority.Input);
    }

    private static bool WorkspaceActionStillAvailable(Control button) =>
        button.IsAttachedToVisualTree() && button.IsEffectivelyEnabled && button.IsEffectivelyVisible;
}
