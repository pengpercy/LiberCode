using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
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
        var remembered = owner.GetDiffReadingPosition(scope.Value);
        if (max == 0 && remembered.Offset > 0) return;
        var offset = remembered.Offset;
        if (remembered.Anchor is { } anchor)
        {
            // If a line vanished or is ambiguous, keep the existing pixel fallback.
            var matching = VisibleDiffLines(scroll).Where(line =>
                line.Path == anchor.Path && line.Number == anchor.Number && line.Marker == anchor.Marker).Take(2).ToArray();
            if (matching.Length == 1)
                offset = scroll.Offset.Y + matching[0].Top - anchor.Top;
        }
        _diffReadingRestored = true;
        scroll.Offset = new Vector(scroll.Offset.X, Math.Clamp(offset, 0, max));
    }

    private void JumpToDiffFileClick(object? sender, RoutedEventArgs args)
    {
        if (sender is not Button { DataContext: DiffFileGroupViewModel { IsShown: true } file } ||
            DiffJumpToFile.Flyout is not { IsOpen: true } flyout ||
            _workspace is not { HasCurrentDiffReadingRows: true, CurrentDiffReadingScope: { } scope } owner ||
            !owner.InspectorDiffFiles.Any(row => ReferenceEquals(file, row))) return;
        var scroll = InspectorDiffScroll;
        if (!scroll.IsEffectivelyVisible || scroll.Viewport.Height <= 0) return;
        var rowPanel = scroll.GetVisualDescendants().OfType<StackPanel>().FirstOrDefault(panel =>
            panel.Name == "DiffChangeFileRow" && panel.IsEffectivelyVisible && ReferenceEquals(panel.DataContext, file));
        if (rowPanel?.TranslatePoint(default, scroll) is not { } origin || !double.IsFinite(origin.Y)) return;

        // Navigate the existing diff viewport, not the selection, file viewer
        // or disclosure. Equal basenames or display labels never choose a row.
        var y = Math.Clamp(scroll.Offset.Y + origin.Y, 0, scroll.ScrollBarMaximum.Y);
        _diffReadingOwner = owner;
        _visibleDiffReadingScope = scope;
        _diffReadingRestored = true;
        owner.SetDiffReadingPosition(scope, y, anchor: null);
        scroll.Offset = new Vector(scroll.Offset.X, y);
        flyout.Hide();
    }

    private void RememberDiffReadingOffset(object? sender, ScrollChangedEventArgs args)
    {
        if (sender is not ScrollViewer scroll || !scroll.IsEffectivelyVisible || !_diffReadingRestored ||
            !ReferenceEquals(_diffReadingOwner, _workspace) ||
            _workspace is not { HasCurrentDiffReadingRows: true, CurrentDiffReadingScope: { } scope } owner ||
            scope != _visibleDiffReadingScope ||
            args.OffsetDelta.Y == 0 || args.ExtentDelta.Y != 0 || args.ViewportDelta.Y != 0) return;

        // Geometry-only changes can clamp the offset but don't choose a new reading location.
        var anchor = VisibleDiffLines(scroll, inViewport: true)
            .Select(line => (MainWindowViewModel.DiffReadingAnchor?)line).FirstOrDefault();
        owner.SetDiffReadingPosition(scope, scroll.Offset.Y, anchor);
    }

    private static IEnumerable<MainWindowViewModel.DiffReadingAnchor> VisibleDiffLines(ScrollViewer scroll, bool inViewport = false)
    {
        foreach (var row in scroll.GetVisualDescendants().OfType<Grid>())
        {
            if (row.Name != "DiffChangeLineRow" || !row.IsEffectivelyVisible || row.Bounds.Height <= 0 ||
                row.DataContext is not DiffLine { Number.Length: > 0 } line ||
                row.TranslatePoint(default, scroll) is not { } point ||
                (inViewport && (point.Y + row.Bounds.Height <= 0 || point.Y >= scroll.Viewport.Height))) continue;
            if (row.GetVisualAncestors().OfType<StackPanel>().FirstOrDefault(parent => parent.Name == "DiffChangeFileRow")
                    ?.DataContext is DiffFileGroupViewModel file)
                yield return new(file.RelativePath, line.Number, line.Marker, point.Y);
        }
    }
}
