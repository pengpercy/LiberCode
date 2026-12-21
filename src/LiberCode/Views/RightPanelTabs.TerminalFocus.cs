using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;
using LiberCode.Controls;
using LiberCode.Core.Projects;
using LiberCode.ViewModels;

namespace LiberCode.Views;

public partial class RightPanelTabs
{
    private sealed class PendingInspectorTerminalFocus(MainWindowViewModel workspace, TopLevel? root, TerminalTab? terminal)
    {
        internal MainWindowViewModel Workspace { get; } = workspace;
        internal TopLevel? Root { get; } = root;
        internal (ProjectActionRoute Route, long Visit) Owner { get; } = workspace.CaptureInspectorTerminalFocusOwner();
        internal string? Conversation => Owner.Route.ThreadId;
        internal bool OwnsCurrentConversation()
        {
            var current = Workspace.CaptureInspectorTerminalFocusOwner();
            return current.Visit == Owner.Visit && Owner.Route.Matches(current.Route);
        }
        internal TerminalTab? Terminal { get; set; } = terminal;
        internal MainWindowViewModel.RetainedInspectorSplit? ExactSplit { get; init; }
        internal IDisposable? Deadline { get; set; }
    }

    private PendingInspectorTerminalFocus? _pendingInspectorTerminalFocus;

    private bool ObserveInspectorTerminalFocusChange(string? property)
    {
        if (property == nameof(MainWindowViewModel.IsInspectorTerminal))
        {
            CancelInspectorTerminalFocus();
            if (_workspace is not { IsInspectorTerminal: true, IsSelectingRetainedInspectorSplit: false } workspace)
                return true;
            var expected = workspace.ActiveTerminal;
            if (expected is not null && !workspace.CanFocusInspectorTerminal(expected)) expected = null;
            var pending = new PendingInspectorTerminalFocus(workspace, TopLevel.GetTopLevel(this), expected);
            ArmInspectorTerminalFocus(pending);
            return true;
        }
        if (_pendingInspectorTerminalFocus is not { } current) return false;
        if (current.ExactSplit is { } split && !current.Workspace.CanRevealRetainedInspectorSplit(split))
        {
            CancelInspectorTerminalFocus();
            return false;
        }
        if ((property is nameof(MainWindowViewModel.ActiveThread) or nameof(MainWindowViewModel.DraftProject)) &&
                !current.OwnsCurrentConversation() ||
            property == nameof(MainWindowViewModel.IsRightPanelOpen) && !current.Workspace.IsRightPanelOpen ||
            property == nameof(MainWindowViewModel.IsOverlayOpen) && current.Workspace.IsOverlayOpen)
        {
            CancelInspectorTerminalFocus();
            return false;
        }
        if (current.ExactSplit is null && property == nameof(MainWindowViewModel.ActiveTerminal))
        {
            if (current.Workspace.ActiveTerminal is { } exact && current.Terminal is { } expected && !ReferenceEquals(exact, expected))
                CancelInspectorTerminalFocus();
            else
                Dispatcher.UIThread.Post(() => TryCompleteInspectorTerminalFocus(current), DispatcherPriority.Loaded);
        }
        return false;
    }

    private void RequestRetainedInspectorSplitFocus(MainWindowViewModel.RetainedInspectorSplit split)
    {
        CancelInspectorTerminalFocus();
        if (_workspace is not { } workspace || !workspace.CanRevealRetainedInspectorSplit(split) ||
            TopLevel.GetTopLevel(this) is not Window root) return;
        var pending = new PendingInspectorTerminalFocus(workspace, root, split.Secondary) { ExactSplit = split };
        pending.Deadline = DispatcherTimer.RunOnce(() =>
        {
            if (ReferenceEquals(_pendingInspectorTerminalFocus, pending)) CancelInspectorTerminalFocus();
        }, TimeSpan.FromMilliseconds(700), DispatcherPriority.Loaded);
        ArmInspectorTerminalFocus(pending);
    }

    private void ArmInspectorTerminalFocus(PendingInspectorTerminalFocus pending)
    {
        _pendingInspectorTerminalFocus = pending;
        LayoutUpdated += RetryInspectorTerminalFocusAfterLayout;
        Dispatcher.UIThread.Post(() => TryCompleteInspectorTerminalFocus(pending), DispatcherPriority.Loaded);
    }

    private void RetryInspectorTerminalFocusAfterLayout(object? sender, EventArgs args)
    {
        if (_pendingInspectorTerminalFocus is { } pending) TryCompleteInspectorTerminalFocus(pending);
    }

    private void TryCompleteInspectorTerminalFocus(PendingInspectorTerminalFocus pending)
    {
        if (!ReferenceEquals(_pendingInspectorTerminalFocus, pending)) return;
        var workspace = pending.Workspace;
        if (!ReferenceEquals(_workspace, workspace) || !ReferenceEquals(TopLevel.GetTopLevel(this), pending.Root) ||
            !pending.OwnsCurrentConversation() || !workspace.IsInspectorTerminal ||
            workspace.IsOverlayOpen || workspace.IsModelPickerOpen)
        {
            CancelInspectorTerminalFocus();
            return;
        }
        if (pending.ExactSplit is { } split)
        {
            if (!workspace.CanRevealRetainedInspectorSplit(split) || !workspace.IsRightPanelOpen ||
                pending.Root is not Window { IsActive: true })
            {
                CancelInspectorTerminalFocus();
                return;
            }
            if (!InspectorTerminalView.IsEffectivelyVisible) return;
            var pane = InspectorTerminalView.GetVisualDescendants().OfType<TerminalCanvas>().FirstOrDefault(canvas =>
                canvas.IsEffectivelyVisible && canvas.IsEffectivelyEnabled && canvas.Bounds.Width > 0 &&
                canvas.Bounds.Height > 0 && ReferenceEquals(canvas.Session, split.Secondary));
            if (pane?.Focus() == true) CancelInspectorTerminalFocus();
            return;
        }
        if (!workspace.IsRightPanelOpen || !InspectorTerminalView.IsEffectivelyVisible) return;
        if (pending.Terminal is null && workspace.ActiveTerminal is { } available &&
            workspace.CanFocusInspectorTerminal(available))
            pending.Terminal = available;
        if (pending.Terminal is { } target)
        {
            if (!ReferenceEquals(workspace.ActiveTerminal, target) || !workspace.CanFocusInspectorTerminal(target)) return;
            var pane = InspectorTerminalView.GetVisualDescendants().OfType<TerminalCanvas>().FirstOrDefault(canvas =>
                canvas.IsEffectivelyVisible && canvas.IsEffectivelyEnabled && ReferenceEquals(canvas.Session, target));
            if (pane?.Focus() != true) return;
        }
        else if (pending.Conversation is not null || !InspectorTerminalView.FocusTerminalPane(0))
        {
            // Only the pre-existing non-conversation blank surface may take
            // focus without an exact terminal attachment.
            return;
        }
        CancelInspectorTerminalFocus();
    }

    internal void CancelInspectorTerminalFocus()
    {
        if (_pendingInspectorTerminalFocus is not { } pending) return;
        _pendingInspectorTerminalFocus = null;
        pending.Deadline?.Dispose();
        LayoutUpdated -= RetryInspectorTerminalFocusAfterLayout;
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        CancelInspectorTerminalFocus();
        base.OnDetachedFromVisualTree(e);
    }
}
