using Avalonia;
using Avalonia.Controls;
using LiberCode.ViewModels;

namespace LiberCode.Views;

public partial class RightPanelTabs
{
    private MainWindowViewModel? _diffReadingOwner;
    private MainWindowViewModel.DiffReadingScope? _visibleDiffReadingScope;
    private bool _diffReadingRestored;

    private void RestoreDiffReadingOffset(object? sender, EventArgs args)
    {
        var scroll = InspectorDiffScroll;
        var scope = _workspace?.CurrentDiffReadingScope;
        if (!ReferenceEquals(_diffReadingOwner, _workspace) || _visibleDiffReadingScope != scope)
        {
            _diffReadingOwner = _workspace;
            _visibleDiffReadingScope = scope;
            _diffReadingRestored = false;
        }

        if (scope is null || _diffReadingRestored || !scroll.IsEffectivelyVisible ||
            _workspace is not { HasCurrentDiffReadingRows: true } owner || scroll.Viewport.Height <= 0) return;
        var max = Math.Max(0, scroll.Extent.Height - scroll.Viewport.Height);
        var remembered = owner.DiffReadingOffset(scope.Value);
        if (max == 0 && remembered > 0) return;
        _diffReadingRestored = true;
        scroll.Offset = new Vector(scroll.Offset.X, Math.Clamp(remembered, 0, max));
    }

    private void RememberDiffReadingOffset(object? sender, ScrollChangedEventArgs args)
    {
        if (sender is not ScrollViewer scroll || !scroll.IsEffectivelyVisible || !_diffReadingRestored ||
            !ReferenceEquals(_diffReadingOwner, _workspace) ||
            _workspace is not { HasCurrentDiffReadingRows: true, CurrentDiffReadingScope: { } scope } owner ||
            scope != _visibleDiffReadingScope ||
            args.OffsetDelta.Y == 0 || args.ExtentDelta.Y != 0 || args.ViewportDelta.Y != 0) return;

        // Geometry-only changes can clamp the offset but don't choose a new reading location.
        owner.SetDiffReadingOffset(scope, scroll.Offset.Y);
    }
}
