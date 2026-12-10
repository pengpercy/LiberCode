using Avalonia.VisualTree;
using LiberCode.Controls;

namespace LiberCode.Views;

public partial class TerminalDrawer
{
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
