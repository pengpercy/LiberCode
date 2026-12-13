using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using LiberCode.Core.Projects;
using LiberCode.ViewModels;

namespace LiberCode.Views;

public partial class RightPanelTabs
{
    private MainWindowViewModel? _diffReadingOwner;
    private MainWindowViewModel.DiffReadingScope? _visibleDiffReadingScope;
    private bool _diffReadingRestored;

    private void WireDiffReadingInput()
    {
        var scroll = InspectorDiffScroll;
        scroll.AddHandler(PointerWheelChangedEvent, (_, args) =>
        {
            if (args.Delta.Y != 0 && (args.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Shift)) == 0 &&
                args.Source is Visual source && source.FindAncestorOfType<ScrollViewer>(includeSelf: true) == scroll)
                KeepUserPosition();
        }, RoutingStrategies.Tunnel);
        scroll.AddHandler(PointerPressedEvent, (_, args) =>
        {
            if (args.GetCurrentPoint(scroll).Properties.IsLeftButtonPressed && args.Source is Visual source &&
                source.FindAncestorOfType<ScrollBar>(includeSelf: true) is { Orientation: Avalonia.Layout.Orientation.Vertical } bar &&
                bar.FindAncestorOfType<ScrollViewer>() == scroll) KeepUserPosition();
        }, RoutingStrategies.Tunnel);

        // A tracked-only frame already scrolls. User input supersedes both
        // the pending jump and remount restoration; geometry changes do not.
        void KeepUserPosition()
        {
            if (!scroll.IsEffectivelyVisible || scroll.ScrollBarMaximum.Y <= 0 ||
                _workspace is not { CurrentDiffReadingScope: { } scope } owner || !owner.CancelDeferredDiffReveal()) return;
            _diffReadingOwner = owner;
            _visibleDiffReadingScope = scope;
            _diffReadingRestored = true;
        }
    }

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

        if (scope is null || !scroll.IsEffectivelyVisible || !scroll.IsAttachedToVisualTree() ||
            _workspace is not { HasCurrentDiffReadingRows: true } owner || scroll.Viewport.Height <= 0) return;
        if (owner.DeferredDiffPath is { } path)
        {
            // Only the final scoped projection can resolve this request. An
            // absent, filtered or ambiguous path must not jump on a later edit.
            var matches = owner.InspectorDiffFiles.Where(row => row.PreviewPath is { } candidate &&
                ProjectWorkspace.PathComparer.Equals(path, candidate)).Take(2).ToArray();
            if (matches is [{ IsShown: true } target])
            {
                TryRevealDiffHeader(owner, scope.Value, target);
                return; // Still pending if the matching header hasn't been arranged.
            }
            owner.CancelDeferredDiffReveal();
        }
        if (_diffReadingRestored) return;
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
        if (TryRevealDiffHeader(owner, scope, file)) flyout.Hide();
    }

    private bool TryRevealDiffHeader(MainWindowViewModel owner, MainWindowViewModel.DiffReadingScope scope,
        DiffFileGroupViewModel file)
    {
        var scroll = InspectorDiffScroll;
        if (!scroll.IsEffectivelyVisible || scroll.Viewport.Height <= 0 || !scroll.IsArrangeValid) return false;
        var rowPanel = scroll.GetVisualDescendants().OfType<StackPanel>().FirstOrDefault(panel =>
            panel.Name == "DiffChangeFileRow" && panel.IsEffectivelyVisible && ReferenceEquals(panel.DataContext, file));
        if (rowPanel is not { IsArrangeValid: true, Bounds.Height: > 0 } ||
            rowPanel.TranslatePoint(default, scroll) is not { } origin || !double.IsFinite(origin.Y)) return false;

        // Navigate the existing diff viewport, not the selection, file viewer
        // or disclosure. Equal basenames or display labels never choose a row.
        var y = Math.Clamp(scroll.Offset.Y + origin.Y, 0, scroll.ScrollBarMaximum.Y);
        owner.CancelDeferredDiffReveal();
        _diffReadingOwner = owner;
        _visibleDiffReadingScope = scope;
        _diffReadingRestored = true;
        owner.SetDiffReadingPosition(scope, y, anchor: null);
        scroll.Offset = new Vector(scroll.Offset.X, y);
        return true;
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
