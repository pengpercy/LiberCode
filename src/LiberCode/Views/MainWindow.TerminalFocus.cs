using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using LiberCode.Controls;
using LiberCode.ViewModels;

namespace LiberCode.Views;

public partial class MainWindow
{
    private readonly Dictionary<string, WeakReference<TerminalTab>> _drawerFocusByThread = new(StringComparer.Ordinal);
    private string? _drawerFocusThread;
    private long _drawerFocusRevision;

    private EventHandler? _pendingManualDrawerFocus;

    private void CancelManualDrawerFocus()
    {
        if (_pendingManualDrawerFocus is not { } pending) return;
        LayoutUpdated -= pending;
        _pendingManualDrawerFocus = null;
    }

    private void RequestManualDrawerFocus(TerminalTab target)
    {
        CancelManualDrawerFocus();
        if (!IsActive || _workspace is not { ActiveThread: not null, IsTerminalOpen: true } workspace) return;
        ++_drawerFocusRevision;
        var owner = workspace.CaptureInspectorTerminalFocusOwner();
        EventHandler? attempt = null;
        attempt = TryFocus;
        _pendingManualDrawerFocus = attempt;
        LayoutUpdated += attempt;
        Dispatcher.UIThread.Post(() => TryFocus(null, EventArgs.Empty), DispatcherPriority.Loaded);

        void TryFocus(object? sender, EventArgs args)
        {
            if (!ReferenceEquals(_pendingManualDrawerFocus, attempt)) return;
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

    private void RememberDrawerFocus(object? sender, FocusChangedEventArgs args)
    {
        CancelManualDrawerFocus();
        ++_drawerFocusRevision;
        if (_workspace?.ActiveThread?.ThreadId is not { } id || args.NewFocusedElement is not Control target) return;
        if (_workspace.IsTerminalOpen && target is TerminalCanvas { Session: { } tab } canvas &&
            Terminal.IsVisualAncestorOf(canvas))
            _drawerFocusByThread[id] = new(tab);
        else if (target == ChatComposer || target == Inspector || ChatComposer.IsVisualAncestorOf(target) ||
            Inspector.IsVisualAncestorOf(target))
            _drawerFocusByThread.Remove(id);
        // A sidebar navigation click is allowed to keep the departing preference.
    }

    private void RestoreDrawerFocus(MainWindowViewModel workspace)
    {
        var id = workspace.ActiveThread?.ThreadId;
        if (id == _drawerFocusThread) return; // A new provider snapshot is not navigation.
        CancelManualDrawerFocus();
        _drawerFocusThread = id;
        var revision = ++_drawerFocusRevision;
        if (id is null || !_drawerFocusByThread.TryGetValue(id, out var saved)) return;
        Dispatcher.UIThread.Post(() =>
        {
            if (revision != _drawerFocusRevision || !ReferenceEquals(_workspace, workspace) ||
                workspace.ActiveThread?.ThreadId != id ||
                workspace.IsOverlayOpen || workspace.IsModelPickerOpen || DeleteConversationOverlay.IsVisible) return;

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
