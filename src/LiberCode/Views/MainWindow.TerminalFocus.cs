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

    private void RememberDrawerFocus(object? sender, FocusChangedEventArgs args)
    {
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
