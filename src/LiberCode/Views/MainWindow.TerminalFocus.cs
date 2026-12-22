using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using LiberCode.Controls;
using LiberCode.ViewModels;

namespace LiberCode.Views;

public partial class MainWindow
{
    // A null target remembers an explicit editor or nonterminal inspector preference. An open
    // drawer with no preference is only a candidate for the next explicit visit.
    private sealed record DrawerFocus(WeakReference<TerminalTab>? Target, bool OpenOnly = false, bool InspectorPane = false);
    private readonly Dictionary<string, DrawerFocus> _drawerFocusByThread = new(StringComparer.Ordinal);
    private string? _drawerFocusThread;
    private long _drawerFocusRevision;

    private EventHandler? _pendingManualDrawerFocus;

    private void CancelManualDrawerFocus()
    {
        if (_pendingManualDrawerFocus is not { } pending) return;
        LayoutUpdated -= pending;
        _pendingManualDrawerFocus = null;
    }

    private void RequestManualDrawerFocus(TerminalTab target) => RequestDrawerFocus(target, entry: null);

    private void RequestDrawerFocus(TerminalTab target, int? entry)
    {
        CancelManualDrawerFocus();
        if (!IsActive || _workspace is not { ActiveThread: not null, IsTerminalOpen: true } workspace) return;
        ++_drawerFocusRevision;
        var owner = workspace.CaptureInspectorTerminalFocusOwner();
        EventHandler? attempt = null;
        attempt = TryFocus;
        _pendingManualDrawerFocus = attempt;
        // A manual open may wait for its pane. Entry gets one chance only:
        // a hidden or unmounted target must not wake up later and steal focus.
        if (entry is null) LayoutUpdated += attempt;
        Dispatcher.UIThread.Post(() => TryFocus(null, EventArgs.Empty), DispatcherPriority.Loaded);

        void TryFocus(object? sender, EventArgs args)
        {
            if (!ReferenceEquals(_pendingManualDrawerFocus, attempt)) return;
            if (entry is not null)
            {
                CancelManualDrawerFocus();
                if (workspace.DrawerEntryRequest != entry || !CanEnterDrawer(workspace, target)) return;
            }
            var current = workspace.CaptureInspectorTerminalFocusOwner();
            if (!IsActive || !IsVisible || !ReferenceEquals(_workspace, workspace) || !workspace.IsTerminalOpen ||
                workspace.IsOverlayOpen || workspace.IsModelPickerOpen || DeleteConversationOverlay.IsVisible ||
                owner.Visit != current.Visit || !owner.Route.Matches(current.Route) ||
                !ReferenceEquals(workspace.ActiveTerminal, target) || !workspace.Terminals.Contains(target) ||
                !workspace.CanFocusInspectorTerminal(target))
            {
                CancelManualDrawerFocus();
                return;
            }

            // The drawer is clipped, not unmounted, while sliding open. Never
            // substitute the inspector's canvas or a pane sharing a display ID.
            if (TerminalPane.Bounds.Height <= 0 || !Terminal.IsEffectivelyVisible) return;
            var pane = Terminal.GetVisualDescendants().OfType<TerminalCanvas>().FirstOrDefault(canvas =>
                canvas.IsEffectivelyVisible && canvas.IsEffectivelyEnabled && canvas.Bounds.Height > 0 &&
                canvas.Bounds.Width > 0 && ReferenceEquals(canvas.Session, target));
            if (pane?.Focus() == true && ReferenceEquals(_pendingManualDrawerFocus, attempt)) CancelManualDrawerFocus();
        }
    }

    private bool CanEnterDrawer(MainWindowViewModel workspace, TerminalTab tab) =>
        IsVisible && IsActive && TerminalPane.Bounds.Height > 0 && Terminal.IsEffectivelyVisible &&
        !DeleteConversationOverlay.IsVisible && !DetailsPopup.IsOpen && _commandPalette is not { IsVisible: true } &&
        workspace.CanEnterLocalDrawer(tab);

    private void RememberOpenDrawer()
    {
        if (_workspace is not { ActiveThread.ThreadId: { } id } workspace ||
            _drawerFocusByThread.TryGetValue(id, out var saved) && !saved.OpenOnly) return;

        // The drawer is shared across threads. Capture the exact visible local
        // tab before RefreshInspector rebinds it, never just the global open bit.
        if (workspace.ActiveTerminal is { } tab && CanEnterDrawer(workspace, tab) &&
            Terminal.GetVisualDescendants().OfType<TerminalCanvas>().Any(canvas =>
                canvas.IsEffectivelyVisible && canvas.IsEffectivelyEnabled && ReferenceEquals(canvas.Session, tab)))
            _drawerFocusByThread[id] = new(new(tab), OpenOnly: true);
        else _drawerFocusByThread.Remove(id);
    }

    private void RememberDrawerFocus(object? sender, FocusChangedEventArgs args)
    {
        CancelManualDrawerFocus();
        ++_drawerFocusRevision;
        _workspace?.DismissDrawerEntry();
        if (_workspace?.ActiveThread?.ThreadId is not { } id || args.NewFocusedElement is not Control target) return;
        if (_workspace.IsTerminalOpen && target is TerminalCanvas { Session: { } tab } canvas &&
            Terminal.IsVisualAncestorOf(canvas))
            _drawerFocusByThread[id] = new(Target: new(tab));
        else if (target is TerminalCanvas { Session: { } inspectorTab } inspectorCanvas &&
            Inspector.IsVisualAncestorOf(inspectorCanvas) && _workspace.IsRightPanelOpen &&
            _workspace.IsInspectorTerminal && _workspace.OwnsInspectorCycleTerminal(inspectorTab))
            _drawerFocusByThread[id] = new(Target: new(inspectorTab), InspectorPane: true);
        else if (target == ChatComposer || target == Inspector || ChatComposer.IsVisualAncestorOf(target) ||
            Inspector.IsVisualAncestorOf(target))
        {
            if (_workspace.IsTerminalOpen) _drawerFocusByThread[id] = new(Target: null);
            else _drawerFocusByThread.Remove(id);
        }
        // A sidebar navigation click is allowed to keep the departing preference.
    }

    private void RestoreDrawerFocus(MainWindowViewModel workspace)
    {
        var id = workspace.ActiveThread?.ThreadId;
        if (id == _drawerFocusThread) return; // A new provider snapshot is not navigation.
        CancelManualDrawerFocus();
        _drawerFocusThread = id;
        var revision = ++_drawerFocusRevision;
        if (id is null || !_drawerFocusByThread.TryGetValue(id, out var preference) || preference.Target is not { } saved) return;
        if (preference.OpenOnly)
        {
            _drawerFocusByThread.Remove(id);
            if (workspace.ExplicitDrawerEntry is { } entry && entry.ThreadId == id &&
                workspace.DrawerEntryRequest == entry.Request && saved.TryGetTarget(out var active) && CanEnterDrawer(workspace, active))
                RequestDrawerFocus(active, entry.Request);
            return;
        }
        Dispatcher.UIThread.Post(() =>
        {
            if (revision != _drawerFocusRevision || !ReferenceEquals(_workspace, workspace) ||
                workspace.ActiveThread?.ThreadId != id ||
                workspace.IsOverlayOpen || workspace.IsModelPickerOpen || DeleteConversationOverlay.IsVisible) return;

            if (preference.InspectorPane)
            {
                // Sidebar return restores only the original visible, still-owned local pane.
                if (!IsActive || !IsVisible || workspace.IsSettingsOpen || DetailsPopup.IsOpen ||
                    _commandPalette is { IsVisible: true } || !workspace.IsRightPanelOpen ||
                    !workspace.IsInspectorTerminal || !saved.TryGetTarget(out var inspectorTab) ||
                    !workspace.OwnsInspectorCycleTerminal(inspectorTab)) return;
                var pane = Inspector.GetVisualDescendants().OfType<TerminalCanvas>().FirstOrDefault(candidate =>
                    candidate.IsEffectivelyVisible && candidate.IsEffectivelyEnabled && candidate.Bounds.Width > 0 &&
                    candidate.Bounds.Height > 0 && ReferenceEquals(candidate.Session, inspectorTab));
                pane?.Focus();
                return;
            }

            if (workspace.IsTerminalOpen && saved.TryGetTarget(out var tab) &&
                (ReferenceEquals(workspace.ActiveTerminal, tab) || ReferenceEquals(workspace.SecondaryTerminal, tab)))
            {
                // A current pane still wins; don't fall back merely because its layout isn't ready.
                if (Terminal.IsEffectivelyVisible)
                {
                    var canvas = Terminal.GetVisualDescendants().OfType<TerminalCanvas>().FirstOrDefault(candidate =>
                        candidate.IsEffectivelyVisible && candidate.IsEffectivelyEnabled && ReferenceEquals(candidate.Session, tab));
                    canvas?.Focus();
                }
                return;
            }

            // The remembered drawer was closed or its pane was removed. Don't select a different
            // terminal or reset the editor selection just to get keyboard input somewhere useful.
            if (ChatComposer.TryFocusEditorPreservingSelection())
                _drawerFocusByThread.Remove(id);
        }, DispatcherPriority.Loaded);
    }
}
