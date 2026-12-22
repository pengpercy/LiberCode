using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using LiberCode.Controls;
using LiberCode.ViewModels;

namespace LiberCode.Views;

public partial class TerminalDrawer
{
    private void FocusTerminalFromLabel(object? sender, RoutedEventArgs args)
    {
        if (sender is not Button { IsEffectivelyVisible: true, IsEffectivelyEnabled: true,
                CommandParameter: TerminalCanvas pane } label ||
            DataContext is not MainWindowViewModel workspace ||
            !ReferenceEquals(label.DataContext, workspace) || !ReferenceEquals(pane.DataContext, workspace) ||
            !IsEffectivelyVisible || !pane.IsEffectivelyVisible || !pane.IsEffectivelyEnabled ||
            !this.IsVisualAncestorOf(label) || !this.IsVisualAncestorOf(pane) ||
            label.Parent is not Grid row || pane.Parent is not TerminalScrollbackHost host ||
            !ReferenceEquals(host.Parent, row) ||
            TopLevel.GetTopLevel(this) is not Window { IsVisible: true } owner ||
            !ReferenceEquals(TopLevel.GetTopLevel(pane), owner))
            return;

        TerminalTab? expected = null;
        if (workspace.IsTerminalSplitHorizontalView)
        {
            if (ReferenceEquals(label, HorizontalActiveTerminalLabel) && ReferenceEquals(pane, HorizontalActiveTerminalCanvas))
                expected = workspace.ActiveTerminal;
            else if (ReferenceEquals(label, HorizontalSecondaryTerminalLabel) && ReferenceEquals(pane, HorizontalSecondaryTerminalCanvas))
                expected = workspace.SecondaryTerminal;
        }
        if (expected is null && workspace.IsTerminalSplitVerticalView)
        {
            if (ReferenceEquals(label, VerticalActiveTerminalLabel) && ReferenceEquals(pane, VerticalActiveTerminalCanvas))
                expected = workspace.ActiveTerminal;
            else if (ReferenceEquals(label, VerticalSecondaryTerminalLabel) && ReferenceEquals(pane, VerticalSecondaryTerminalCanvas))
                expected = workspace.SecondaryTerminal;
        }
        if (expected is null || !ReferenceEquals(pane.Session, expected) || !workspace.Terminals.Contains(expected))
            return;

        // Only the currently mounted pane receives focus; the active tab and
        // its physical position stay independent from this label gesture.
        args.Handled = pane.Focus(NavigationMethod.Pointer);
    }

    // The drawer's XAML declares panes in left-to-right/top-to-bottom order.
    // This method only moves focus among the mounted native controls: it does
    // not create, reveal, switch, resize, or write to any terminal session.
    internal bool FocusTerminalPane(int direction)
    {
        if (!IsEffectivelyVisible) return false;
        var panes = this.GetVisualDescendants().OfType<TerminalCanvas>()
            .Where(pane => pane.IsEffectivelyVisible).ToArray();
        if (panes.Length == 0) return false;
        var current = Array.FindIndex(panes, pane => pane.IsFocused);
        var step = Math.Sign(direction);
        var target = current < 0 ? (step < 0 ? panes.Length - 1 : 0) :
            (current + panes.Length + step) % panes.Length;
        return panes[target].Focus();
    }
}
