using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using LiberCode.Controls;
using LiberCode.ViewModels;

namespace LiberCode.Views;

public partial class MainWindow
{
    private sealed class PendingSideReplyFocus(MainWindowViewModel workspace, MainWindowViewModel.SideReplyFocusOwner owner,
        IInputElement? anchor, (double ConversationWidth, double InspectorWidth)? inlineOpeningLayout)
    {
        internal MainWindowViewModel Workspace { get; } = workspace;
        internal MainWindowViewModel.SideReplyFocusOwner Owner { get; } = owner;
        internal IInputElement? Anchor { get; } = anchor;
        internal (double ConversationWidth, double InspectorWidth)? InlineOpeningLayout { get; } = inlineOpeningLayout;
        internal IDisposable? Deadline { get; set; }
    }

    private MainWindowViewModel? _sideFocusWorkspace;
    private PendingSideReplyFocus? _pendingSideReplyFocus;
    private long _sideReplyInputRevision;

    private void WireOwnedSideReplyFocus()
    {
        AddHandler(KeyDownEvent, (_, _) => RetireSideReplyFocus(), RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(PointerPressedEvent, (_, _) => RetireSideReplyFocus(), RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(TextInputEvent, (_, _) => RetireSideReplyFocus(), RoutingStrategies.Tunnel, handledEventsToo: true);
        // A newer accessibility or programmatic focus request can move away
        // and back to the same control without a raw input event.
        AddHandler(GotFocusEvent, (_, _) => RetireSideReplyFocus(), RoutingStrategies.Bubble, handledEventsToo: true);
        Deactivated += (_, _) => RetireSideReplyFocus();
    }

    private void BindSideReplyFocusOwner(MainWindowViewModel? workspace)
    {
        if (ReferenceEquals(_sideFocusWorkspace, workspace)) return;
        RetireSideReplyFocus();
        if (_sideFocusWorkspace is { } previous) previous.OwnedSideReplyFocusRequested -= RequestOwnedSideReplyFocusFromLink;
        _sideFocusWorkspace = workspace;
        if (workspace is not null) workspace.OwnedSideReplyFocusRequested += RequestOwnedSideReplyFocusFromLink;
    }

    private (long Input, long Visit, string? Parent, string? Child)? CaptureExplicitSideReplyEntry(MainWindowViewModel workspace, string panel) =>
        panel == "Side Thread" && (!workspace.IsRightPanelOpen || !workspace.IsSideThreadTab)
            ? (_sideReplyInputRevision, workspace.ComposerDraftVisit, workspace.ActiveThread?.ThreadId, workspace.SideThread?.ThreadId)
            : null;

    private void RequestFocusAfterSideReplyEntry(MainWindowViewModel workspace,
        (long Input, long Visit, string? Parent, string? Child)? entry)
    {
        // Reopening an existing local child is explicit. Selecting a generic
        // panel or restoring a tab through a passive property update is not.
        if (!ReferenceEquals(_sideFocusWorkspace, workspace) || entry is not { } requested ||
            requested.Input != _sideReplyInputRevision ||
            workspace.CaptureSideReplyFocusOwner() is not { } owner || owner.Visit != requested.Visit ||
            owner.Parent != requested.Parent || owner.Child != requested.Child)
            return;
        RequestOwnedSideReplyFocus(owner);
    }

    // Only the native transcript link event can carry inline-reflow ownership.
    // Add/Tab reopening never inherits it from whatever was previously focused.
    private void RequestOwnedSideReplyFocusFromLink(MainWindowViewModel.SideReplyFocusOwner owner) =>
        RequestOwnedSideReplyFocus(owner, fromNativeLink: true);

    private void RequestOwnedSideReplyFocus(MainWindowViewModel.SideReplyFocusOwner owner, bool fromNativeLink = false)
    {
        CancelSideReplyFocus();
        if (_sideFocusWorkspace is not { } workspace || !CanTakeSideReplyFocus(workspace) ||
            workspace.CaptureSideReplyFocusOwner() != owner) return;

        var anchor = FocusManager?.GetFocusedElement();
        (double, double)? inlineOpeningLayout = fromNativeLink &&
            anchor is InlineLinkButton { Name: "NativeThreadLink" } link &&
            TopLevel.GetTopLevel(link) == this && Timeline.IsVisualAncestorOf(link)
                ? (ConversationPane.Bounds.Width, Inspector.Bounds.Width)
                : null;
        var pending = new PendingSideReplyFocus(workspace, owner, anchor, inlineOpeningLayout);
        _pendingSideReplyFocus = pending;
        LayoutUpdated += FocusSideReplyAfterLayout;
        workspace.PropertyChanged += CheckSideReplyFocusOwner;
        pending.Deadline = DispatcherTimer.RunOnce(() =>
        {
            if (ReferenceEquals(_pendingSideReplyFocus, pending)) CancelSideReplyFocus();
        }, TimeSpan.FromSeconds(2));
        Dispatcher.UIThread.Post(() =>
        {
            if (ReferenceEquals(_pendingSideReplyFocus, pending)) FocusSideReplyAfterLayout(null, EventArgs.Empty);
        }, DispatcherPriority.Loaded);
    }

    private void RetireSideReplyFocus()
    {
        ++_sideReplyInputRevision;
        CancelSideReplyFocus();
    }

    private void CancelSideReplyFocus()
    {
        if (_pendingSideReplyFocus is not { } pending) return;
        _pendingSideReplyFocus = null;
        pending.Deadline?.Dispose();
        LayoutUpdated -= FocusSideReplyAfterLayout;
        pending.Workspace.PropertyChanged -= CheckSideReplyFocusOwner;
    }

    private bool StillOwnsSideReplyFocus(PendingSideReplyFocus pending)
    {
        if (!CanTakeSideReplyFocus(pending.Workspace) ||
            pending.Workspace.CaptureSideReplyFocusOwner() != pending.Owner) return false;

        var focused = FocusManager?.GetFocusedElement();
        if (ReferenceEquals(focused, pending.Anchor)) return true;

        // Expanding the side pane reflows the transcript. Avalonia may clear
        // focus while reattaching its inline button, without focusing a new
        // control. Never take over from an actual newer control; all newer
        // key, pointer, text, focus and window activity still retires the token.
        return focused is null && pending.InlineOpeningLayout is { } opening &&
            pending.Anchor is InlineLinkButton link &&
            (!link.IsEffectivelyVisible || TopLevel.GetTopLevel(link) != this ||
             (Inspector.Bounds.Width > opening.InspectorWidth &&
              ConversationPane.Bounds.Width < opening.ConversationWidth));
    }

    private void CheckSideReplyFocusOwner(object? sender, PropertyChangedEventArgs args)
    {
        if (_pendingSideReplyFocus is { } pending && !StillOwnsSideReplyFocus(pending)) CancelSideReplyFocus();
    }

    private void FocusSideReplyAfterLayout(object? sender, EventArgs args)
    {
        if (_pendingSideReplyFocus is not { } pending) return;
        if (!StillOwnsSideReplyFocus(pending))
        {
            CancelSideReplyFocus();
            return;
        }
        if (Inspector.Bounds.Width <= 0 || Inspector.Bounds.Height <= 0 ||
            Inspector.FindControl<TextBox>("SideReplyInput") is not { IsEffectivelyVisible: true, IsEffectivelyEnabled: true,
                Focusable: true, IsReadOnly: false, IsMeasureValid: true, IsArrangeValid: true } editor ||
            TopLevel.GetTopLevel(editor) != this || editor.Bounds.Width <= 0 || editor.Bounds.Height <= 0) return;

        // Recheck durable ownership only for an actual focus attempt. If the
        // control rejects focus, keep the same guarded request for its next
        // layout pass; never reacquire a retired request.
        if (!pending.Workspace.OwnsDurableSideReplyFocus(pending.Owner))
        {
            CancelSideReplyFocus();
            return;
        }
        if (editor.Focus(NavigationMethod.Directional) && ReferenceEquals(_pendingSideReplyFocus, pending))
            CancelSideReplyFocus();
    }

    private bool TryFocusSideReplyActions(MainWindowViewModel workspace) =>
        CanTakeSideReplyFocus(workspace) && workspace.CaptureSideReplyFocusOwner() is { } owner &&
        Inspector.FindControl<Button>("BringSideReplyBack") is { IsEffectivelyVisible: true, IsEffectivelyEnabled: true,
            Focusable: true } action && TopLevel.GetTopLevel(action) == this && action.Bounds.Width > 0 && action.Bounds.Height > 0 &&
        workspace.OwnsDurableSideReplyFocus(owner) && action.Focus(NavigationMethod.Directional);

    private bool CanTakeSideReplyFocus(MainWindowViewModel workspace) =>
        ReferenceEquals(_workspace, workspace) && IsActive && IsVisible &&
        !workspace.IsSettingsOpen && !workspace.IsOverlayOpen && !workspace.IsModelPickerOpen && !workspace.IsComposerMenuOpen &&
        !DetailsPopup.IsOpen && !DeleteConversationOverlay.IsVisible && _conversationTitleEdit is null &&
        _commandPalette is not { IsVisible: true } && !OpenedPopups.Any(popup => popup.IsLightDismissEnabled);
}
