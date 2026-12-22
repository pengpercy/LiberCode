using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;

namespace LiberCode.Views;

public partial class MainWindow
{
    private const double InspectorTabStripBudget = 460;
    private const double InspectorTabPagingButtonFootprint = 28;
    private const double InspectorTabPagingEpsilon = 0.5;

    private void OnInspectorTabScrollChanged(object? sender, ScrollChangedEventArgs args)
    {
        if (sender is not ScrollViewer scroll || !ReferenceEquals(scroll, InspectorTabScroll) ||
            InspectorTabPageLeft is not { } left || InspectorTabPageRight is not { } right)
            return;

        // Compare with the original full strip budget, not the viewport that
        // shrinks when the arrows appear. Otherwise the arrows can sustain their
        // own overflow after a panel closes.
        var overflow = double.IsFinite(scroll.Extent.Width) &&
            scroll.Extent.Width > InspectorTabStripBudget + InspectorTabPagingEpsilon;
        scroll.MaxWidth = overflow ? InspectorTabStripBudget - 2 * InspectorTabPagingButtonFootprint : InspectorTabStripBudget;
        left.IsVisible = right.IsVisible = overflow;
        if (!overflow)
        {
            left.IsEnabled = right.IsEnabled = false;
            if (scroll.Offset.X != 0) scroll.Offset = new Vector(0, scroll.Offset.Y);
            return;
        }

        var maxOffset = Math.Max(0, scroll.Extent.Width - scroll.Viewport.Width);
        left.IsEnabled = scroll.Offset.X > InspectorTabPagingEpsilon;
        right.IsEnabled = double.IsFinite(scroll.Viewport.Width) && scroll.Viewport.Width > 0 &&
            scroll.Offset.X < maxOffset - InspectorTabPagingEpsilon;
    }

    private void PageInspectorTabs(object? sender, RoutedEventArgs args)
    {
        if (sender is not Button { IsEffectivelyVisible: true, IsEffectivelyEnabled: true } button ||
            InspectorTabScroll is not { IsEffectivelyVisible: true } scroll)
            return;
        var direction = ReferenceEquals(button, InspectorTabPageLeft) ? -1 :
            ReferenceEquals(button, InspectorTabPageRight) ? 1 : 0;
        var width = scroll.Viewport.Width;
        if (direction == 0 || !double.IsFinite(width) || width <= 0 || !double.IsFinite(scroll.Extent.Width))
            return;
        var maxOffset = Math.Max(0, scroll.Extent.Width - width);
        scroll.Offset = new Vector(Math.Clamp(scroll.Offset.X + direction * width, 0, maxOffset), scroll.Offset.Y);
        args.Handled = true;
    }
}
