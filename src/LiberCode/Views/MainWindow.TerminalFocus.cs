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
        if (id is null || !workspace.IsTerminalOpen || !_drawerFocusByThread.TryGetValue(id, out var saved) ||
            !saved.TryGetTarget(out var tab)) return;
        Dispatcher.UIThread.Post(() =>
        {
            if (revision != _drawerFocusRevision || !ReferenceEquals(_workspace, workspace) ||
                workspace.ActiveThread?.ThreadId != id || !workspace.IsTerminalOpen || !Terminal.IsEffectivelyVisible ||
                workspace.IsOverlayOpen || workspace.IsModelPickerOpen || DeleteConversationOverlay.IsVisible) return;
            var canvas = Terminal.GetVisualDescendants().OfType<TerminalCanvas>().FirstOrDefault(candidate =>
                candidate.IsEffectivelyVisible && candidate.IsEffectivelyEnabled && ReferenceEquals(candidate.Session, tab));
            canvas?.Focus();
        }, DispatcherPriority.Loaded);
    }
}
