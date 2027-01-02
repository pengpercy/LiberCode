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
    private sealed record InspectorComposerClaim(MainWindowViewModel Workspace, string Context, long Visit,
        TextBox Editor, string? EditorText, string DraftText, int Caret, int SelectionStart, int SelectionEnd,
        Button? LastTabClose = null);

    private InspectorComposerClaim? _inspectorComposerOrigin;
    private InspectorComposerClaim? _pendingInspectorComposerReturn;
    private bool _inspectorHeldComposerReturnFocus;

    private void WireInspectorComposerFocus()
    {
        AddHandler(GotFocusEvent, (_, args) =>
        {
            if (args.Source is not Visual target) return;
            if (_pendingInspectorComposerReturn is { } pending &&
                !ReferenceEquals(target, this) && !ReferenceEquals(target, pending.Editor) &&
                !IsInspectorComposerReturnTarget(target))
                _pendingInspectorComposerReturn = null;

            if (_inspectorComposerOrigin is not { } origin || !origin.Workspace.IsRightPanelOpen) return;
            if (IsInspectorComposerReturnTarget(target))
            {
                _inspectorHeldComposerReturnFocus = true;
                if (origin.LastTabClose is not null)
                    _inspectorComposerOrigin = origin with { LastTabClose = null };
            }
            else if (target is Button close && IsOwnedLastFilesTabClose(origin, close))
            {
                // The exact selected last-tab close belongs to this Inspector
                // visit, although its native control lives in the titlebar.
                _inspectorHeldComposerReturnFocus = true;
                _inspectorComposerOrigin = origin with { LastTabClose = close };
            }
            else
            {
                // Returning to the editor while the panel is still open is a
                // new visit to its caret; do not replay the original selection.
                if (_inspectorHeldComposerReturnFocus || !ReferenceEquals(target, origin.Editor))
                    _inspectorComposerOrigin = null;
                _inspectorHeldComposerReturnFocus = false;
            }
        }, RoutingStrategies.Bubble, handledEventsToo: true);
        AddHandler(KeyDownEvent, (_, _) => _pendingInspectorComposerReturn = null,
            RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(PointerPressedEvent, (_, _) => _pendingInspectorComposerReturn = null,
            RoutingStrategies.Tunnel, handledEventsToo: true);
        Deactivated += (_, _) => CancelInspectorComposerFocus();
        Closed += (_, _) => CancelInspectorComposerFocus();
    }

    private void CancelInspectorComposerFocus()
    {
        _inspectorComposerOrigin = null;
        _pendingInspectorComposerReturn = null;
        _inspectorHeldComposerReturnFocus = false;
    }

    private bool IsInspectorComposerReturnTarget(Visual target) =>
        ReferenceEquals(target, CloseInspectorButton) ||
        ReferenceEquals(target, Inspector) || Inspector.IsVisualAncestorOf(target);

    private bool IsOwnedLastFilesTabClose(InspectorComposerClaim claim, Button close) =>
        InspectorComposerScopeIsCurrent(claim) && claim.Workspace.IsRightPanelOpen &&
        claim.Workspace.IsFilesTab && !claim.Workspace.IsInspectorTextEditing &&
        claim.Workspace.InspectorTabs.Count == 1 &&
        claim.Workspace.InspectorTabs[0] is { Id: "Files", IsSelected: true } tab &&
        ReferenceEquals(close.DataContext, tab) &&
        ReferenceEquals(close.Command, claim.Workspace.CloseInspectorTabCommand) &&
        ReferenceEquals(close.CommandParameter, tab) && close.Classes.Contains("tabCloseBtn") &&
        close.IsEffectivelyVisible && close.IsEffectivelyEnabled && close.IsAttachedToVisualTree() &&
        InspectorTabScroll.IsEffectivelyVisible && InspectorTabScroll.IsVisualAncestorOf(close) &&
        ReferenceEquals(TopLevel.GetTopLevel(close), this);

    private static bool InspectorComposerLastTabRemoved(InspectorComposerClaim claim) =>
        claim.LastTabClose is null ||
        claim.Workspace.InspectorTabs.Count == 0 && claim.Workspace.ActiveRightPanelTab.Length == 0;

    private bool InspectorComposerScopeIsCurrent(InspectorComposerClaim claim) =>
        ReferenceEquals(_workspace, claim.Workspace) && IsActive && IsEffectivelyVisible &&
        claim.Workspace.ComposerContextId == claim.Context && claim.Workspace.ComposerDraftVisit == claim.Visit &&
        string.Equals(claim.Workspace.ComposerText, claim.DraftText, StringComparison.Ordinal) &&
        string.Equals(claim.Editor.Text, claim.EditorText, StringComparison.Ordinal) &&
        !claim.Workspace.IsOverlayOpen && !claim.Workspace.IsSettingsOpen && !claim.Workspace.IsComposerMenuOpen &&
        !claim.Workspace.IsModelPickerOpen && !claim.Workspace.IsSearchingThreads &&
        _commandPalette is not { IsVisible: true } &&
        claim.Editor.Name == "MessageInput" && claim.Editor.IsEffectivelyEnabled && claim.Editor.IsEffectivelyVisible &&
        ChatComposer.IsVisualAncestorOf(claim.Editor) && ReferenceEquals(TopLevel.GetTopLevel(claim.Editor), this);

    private void TrackInspectorComposerFocus(MainWindowViewModel workspace)
    {
        // Once collapsed, another opening always supersedes the preceding close's
        // posted return. The capture belongs to one concrete editor visit.
        _pendingInspectorComposerReturn = null;
        var focused = FocusManager?.GetFocusedElement() as Visual;
        if (workspace.IsRightPanelOpen)
        {
            _inspectorComposerOrigin = null;
            _inspectorHeldComposerReturnFocus = false;
            if (focused is TextBox { Name: "MessageInput" } input &&
                workspace.ComposerContextId is { } context)
            {
                var origin = new InspectorComposerClaim(workspace, context, workspace.ComposerDraftVisit, input,
                    input.Text, workspace.ComposerText, input.CaretIndex, input.SelectionStart, input.SelectionEnd);
                if (InspectorComposerScopeIsCurrent(origin)) _inspectorComposerOrigin = origin;
            }
            return;
        }

        var claim = _inspectorComposerOrigin;
        var heldFocus = _inspectorHeldComposerReturnFocus;
        _inspectorComposerOrigin = null;
        _inspectorHeldComposerReturnFocus = false;
        // A binding may remove focused content before this property callback.
        // In that case only last focus observed inside this inspector qualifies.
        var closingFromInspector = focused is not null && IsInspectorComposerReturnTarget(focused) ||
            heldFocus && (focused is null || ReferenceEquals(focused, this));
        if (claim is null || !closingFromInspector || !InspectorComposerScopeIsCurrent(claim) ||
            !InspectorComposerLastTabRemoved(claim)) return;

        _pendingInspectorComposerReturn = claim;
        Dispatcher.UIThread.Post(() =>
        {
            if (!ReferenceEquals(_pendingInspectorComposerReturn, claim)) return;
            _pendingInspectorComposerReturn = null;
            if (workspace.IsRightPanelOpen || !InspectorComposerScopeIsCurrent(claim) ||
                !InspectorComposerLastTabRemoved(claim)) return;
            var current = FocusManager?.GetFocusedElement() as Visual;
            if (current is not null && !ReferenceEquals(current, this) &&
                !ReferenceEquals(current, claim.Editor) && !IsInspectorComposerReturnTarget(current))
                return;
            // A plain Avalonia focus can collapse the TextBox selection. Set
            // the caret first, then restore the original ordered endpoints.
            if (!claim.Editor.Focus() || !claim.Editor.IsFocused || workspace.IsRightPanelOpen ||
                !InspectorComposerScopeIsCurrent(claim))
                return;
            claim.Editor.CaretIndex = claim.Caret;
            claim.Editor.SelectionStart = claim.SelectionStart;
            claim.Editor.SelectionEnd = claim.SelectionEnd;
        }, DispatcherPriority.Input);
    }
}
