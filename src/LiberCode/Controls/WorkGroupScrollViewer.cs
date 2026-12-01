using Avalonia;
using Avalonia.Controls;
using Avalonia.VisualTree;
using LiberCode.ViewModels;

namespace LiberCode.Controls;

public sealed class WorkGroupScrollViewer : ScrollViewer
{
    internal const double CompactStepHeight = 24;
    private const double CompactHeightLimit = 288;
    private readonly Dictionary<TurnActivityViewModel, double> _detailHeights = [];

    protected override Type StyleKeyOverride => typeof(ScrollViewer);

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (TopLevel.GetTopLevel(this) is { } window)
            UpdateHeightLimit(window.ClientSize.Height);
        LayoutUpdated += UpdateHeightLimit;
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        LayoutUpdated -= UpdateHeightLimit;
        _detailHeights.Clear();
        base.OnDetachedFromVisualTree(e);
    }

    private void UpdateHeightLimit(object? sender, EventArgs e)
    {
        if (IsEffectivelyVisible && TopLevel.GetTopLevel(this) is { } window)
            UpdateHeightLimit(window.ClientSize.Height);
    }

    private void UpdateHeightLimit(double windowHeight)
    {
        // Match T3's min(18rem, 50dvh) list cap. Only individually open details add height.
        if (Content is ItemsControl list)
        {
            foreach (var row in list.GetRealizedContainers())
                if (row.DataContext is TurnActivityViewModel { IsExpanded: true } step)
                    _detailHeights[step] = Math.Max(0, row.Bounds.Height - CompactStepHeight);

            if (_detailHeights.Count > 0)
            {
                var expanded = list.Items.OfType<TurnActivityViewModel>().Where(step => step.IsExpanded).ToHashSet();
                foreach (var step in _detailHeights.Keys.Where(step => !expanded.Contains(step)).ToArray())
                    _detailHeights.Remove(step);
            }
        }
        var compactHeight = windowHeight > 0 ? Math.Min(CompactHeightLimit, windowHeight / 2) : CompactHeightLimit;
        var limit = compactHeight + _detailHeights.Values.Sum();
        if (MaxHeight != limit) MaxHeight = limit;
    }
}
