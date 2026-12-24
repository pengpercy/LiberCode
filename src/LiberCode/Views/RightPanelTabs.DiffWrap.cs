using System.ComponentModel;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using LiberCode.Core.Git;
using LiberCode.ViewModels;

namespace LiberCode.Views;

public partial class RightPanelTabs
{
    private sealed record DiffWrapScope(MainWindowViewModel Workspace, MainWindowViewModel.DiffReadingMemoryScope Reading,
        int Frame, long Visit, Window Window);
    private sealed record DiffWrapBody(DiffWrapScope Scope, DiffFileGroupViewModel File, StackPanel Container,
        ScrollViewer Inner);
    private sealed record DiffWrapAnchor(DiffWrapBody Body, Grid Row, DiffLine Line, double Top);

    private DiffWrapScope? _diffWrapScope;
    private readonly Dictionary<ScrollViewer, DiffWrapBody> _diffWrapBodies = [];
    private DiffWrapAnchor? _diffWrapAnchor;
    private DiffWrapBody? _diffWrapBarOwner;
    private DiffWrapBody? _diffWrapGestureOwner;
    private IPointer? _diffWrapPointer;
    private bool _diffNoWrap;
    private bool _mirroringDiffWrapBar;

    private void WireDiffWrap()
    {
        InspectorDiffScroll.LayoutUpdated += (_, _) =>
        {
            RefreshDiffWrap();
            RestoreDiffWrapAnchor();
        };
        InspectorDiffScroll.ScrollChanged += (_, change) =>
        {
            if (_diffNoWrap && (ReferenceEquals(change.Source, InspectorDiffScroll) ||
                change.Source is ScrollViewer inner && _diffWrapBodies.ContainsKey(inner)))
                MirrorDiffWrapBar();
        };
        // A new explicit vertical reading gesture supersedes queued geometry.
        InspectorDiffScroll.AddHandler(PointerPressedEvent, (_, _) => _diffWrapAnchor = null,
            RoutingStrategies.Tunnel, handledEventsToo: true);
        InspectorDiffScroll.AddHandler(PointerWheelChangedEvent, (_, _) => _diffWrapAnchor = null,
            RoutingStrategies.Tunnel, handledEventsToo: true);
        InspectorDiffHorizontalBar.ValueChanged += (_, _) =>
        {
            if (_mirroringDiffWrapBar || !_diffNoWrap || !InspectorDiffHorizontalBar.IsEffectivelyVisible ||
                _diffWrapBarOwner is not { } owner || !OwnsDiffWrapBody(owner) ||
                !owner.Scope.Window.IsActive ||
                (_diffWrapPointer is not null && !ReferenceEquals(owner, _diffWrapGestureOwner)) ||
                !double.IsFinite(InspectorDiffHorizontalBar.Value)) return;
            owner.Inner.Offset = new Vector(InspectorDiffHorizontalBar.Value, 0);
        };
        InspectorDiffHorizontalBar.AddHandler(PointerPressedEvent, (_, e) =>
        {
            if (e.GetCurrentPoint(InspectorDiffHorizontalBar).Properties.IsLeftButtonPressed)
            {
                _diffWrapPointer = e.Pointer;
                _diffWrapGestureOwner = _diffWrapBarOwner;
            }
        }, RoutingStrategies.Tunnel, handledEventsToo: true);
        InspectorDiffHorizontalBar.AddHandler(PointerReleasedEvent, (_, e) => EndDiffWrapGesture(e.Pointer),
            RoutingStrategies.Bubble, handledEventsToo: true);
        InspectorDiffHorizontalBar.AddHandler(PointerCaptureLostEvent, (_, e) => EndDiffWrapGesture(e.Pointer),
            RoutingStrategies.Bubble, handledEventsToo: true);
        DetachedFromVisualTree += (_, _) => RetireDiffWrap();
        DataContextChanged += (_, _) => RetireDiffWrap();
    }

    private void EndDiffWrapGesture(IPointer pointer)
    {
        if (!ReferenceEquals(pointer, _diffWrapPointer)) return;
        _diffWrapPointer = null;
        _diffWrapGestureOwner = null;
    }

    private DiffWrapScope? CurrentDiffWrapScope() =>
        _workspace is { CanUseInspectorDiffWrap: true, CurrentDiffReadingMemoryScope: { } reading,
            CurrentDiffReadingMemoryFrame: { } frame } vm && ReferenceEquals(DataContext, vm) &&
        this.IsAttachedToVisualTree() && InspectorDiffScroll.IsAttachedToVisualTree() &&
        InspectorDiffScroll.IsEffectivelyVisible && DiffReviewFileList.IsEffectivelyVisible &&
        TopLevel.GetTopLevel(this) is Window { IsVisible: true } window
            ? new(vm, reading, frame, vm.ComposerDraftVisit, window) : null;

    private bool OwnsDiffWrapBody(DiffWrapBody body) =>
        ReferenceEquals(_diffWrapScope, body.Scope) && CurrentDiffWrapScope() == body.Scope &&
        _diffWrapBodies.TryGetValue(body.Inner, out var current) && ReferenceEquals(current, body) &&
        ReferenceEquals(body.Container.DataContext, body.File) && ReferenceEquals(body.Inner.DataContext, body.File) &&
        body.Container.IsAttachedToVisualTree() && body.Inner.IsAttachedToVisualTree() &&
        body.Container.IsEffectivelyVisible && body.Inner.IsEffectivelyVisible &&
        body.Container.IsVisualAncestorOf(body.Inner) && DiffReviewFileList.IsVisualAncestorOf(body.Container) &&
        ReferenceEquals(TopLevel.GetTopLevel(body.Inner), body.Scope.Window) &&
        body.Scope.Workspace.CanUseInspectorDiffWrapFile(body.File);

    private static IEnumerable<Grid> DiffWrapRows(ScrollViewer inner) => inner.GetVisualDescendants().OfType<Grid>()
        .Where(row => row.Name == "DiffChangeLineRow" && row.DataContext is DiffLine);

    private static SelectableTextBlock? DiffWrapText(Grid row) =>
        row.Children.OfType<SelectableTextBlock>().SingleOrDefault(text => Grid.GetColumn(text) == 2);

    private DiffWrapBody? EnsureDiffWrapBody(ScrollViewer inner)
    {
        if (_diffWrapBodies.TryGetValue(inner, out var known))
        {
            if (OwnsDiffWrapBody(known)) return known;
            RemoveDiffWrapBody(known);
        }
        if (_diffWrapScope is not { } scope || CurrentDiffWrapScope() != scope ||
            inner.Name != "DiffUnifiedHorizontal" || inner.DataContext is not DiffFileGroupViewModel file ||
            inner.GetVisualAncestors().OfType<StackPanel>().FirstOrDefault(x => x.Name == "DiffChangeFileRow") is not { } container ||
            !ReferenceEquals(container.DataContext, file) || !inner.IsAttachedToVisualTree() ||
            !inner.IsEffectivelyVisible || !DiffReviewFileList.IsVisualAncestorOf(container) ||
            !ReferenceEquals(TopLevel.GetTopLevel(inner), scope.Window) ||
            !scope.Workspace.CanUseInspectorDiffWrapFile(file) ||
            !DiffWrapRows(inner).Any() ||
            file.Lines.Any(line => GitHunkLinePreview.Measure(line.Marker, line.Source).Omitted != 0))
            return null;

        var body = new DiffWrapBody(scope, file, container, inner);
        _diffWrapBodies.Add(inner, body);
        file.PropertyChanged += DiffWrapFileChanged;
        inner.DetachedFromVisualTree += DiffWrapBodyDetached;
        inner.DataContextChanged += DiffWrapBodyContextChanged;
        ApplyDiffWrapBody(body, _diffNoWrap);
        return body;
    }

    private void DiffWrapFileChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (sender is not DiffFileGroupViewModel file) return;
        foreach (var body in _diffWrapBodies.Values.Where(body => ReferenceEquals(body.File, file)).ToArray())
            if (!OwnsDiffWrapBody(body)) RemoveDiffWrapBody(body);
    }

    private void DiffWrapBodyDetached(object? sender, VisualTreeAttachmentEventArgs args)
    {
        if (sender is ScrollViewer inner && _diffWrapBodies.TryGetValue(inner, out var body)) RemoveDiffWrapBody(body);
    }

    private void DiffWrapBodyContextChanged(object? sender, EventArgs args)
    {
        if (sender is ScrollViewer inner && _diffWrapBodies.TryGetValue(inner, out var body)) RemoveDiffWrapBody(body);
    }

    private void RemoveDiffWrapBody(DiffWrapBody body)
    {
        if (!_diffWrapBodies.Remove(body.Inner)) return;
        body.File.PropertyChanged -= DiffWrapFileChanged;
        body.Inner.DetachedFromVisualTree -= DiffWrapBodyDetached;
        body.Inner.DataContextChanged -= DiffWrapBodyContextChanged;
        if (_diffWrapAnchor is { } anchor && ReferenceEquals(anchor.Body, body)) _diffWrapAnchor = null;
        if (ReferenceEquals(_diffWrapBarOwner, body)) _diffWrapBarOwner = null;
        ApplyDiffWrapBody(body, false);
    }

    private void ObserveDiffWrap(string? property)
    {
        if (property is nameof(MainWindowViewModel.DeferredDiffPath) or nameof(MainWindowViewModel.IgnoreDiffWhitespace) or
            nameof(MainWindowViewModel.HideDiffTestFiles) or nameof(MainWindowViewModel.SourceFirstDiff)) _diffWrapAnchor = null;
        if (_diffWrapScope is { } scope && CurrentDiffWrapScope() != scope)
            RetireDiffWrap();
    }

    private void RetireDiffWrap()
    {
        _diffWrapScope = null;
        _diffWrapAnchor = null;
        _diffNoWrap = false;
        _diffWrapBarOwner = null;
        foreach (var body in _diffWrapBodies.Values.ToArray()) RemoveDiffWrapBody(body);
        InspectorDiffWrap.IsVisible = false;
        MirrorDiffWrapBar();
    }

    private void RefreshDiffWrap()
    {
        var current = CurrentDiffWrapScope();
        if (_diffWrapScope is { } previous && current != previous) RetireDiffWrap();
        if (current is null) return;
        _diffWrapScope ??= current;
        foreach (var body in _diffWrapBodies.Values.ToArray())
            if (!OwnsDiffWrapBody(body)) RemoveDiffWrapBody(body);
        foreach (var inner in DiffReviewFileList.GetVisualDescendants().OfType<ScrollViewer>()
                     .Where(inner => inner.Name == "DiffUnifiedHorizontal"))
            EnsureDiffWrapBody(inner);
        InspectorDiffWrap.IsVisible = _diffWrapBodies.Count > 0;
        UpdateDiffWrapLabel();
        MirrorDiffWrapBar();
    }

    private void ApplyDiffWrapBody(DiffWrapBody body, bool noWrap)
    {
        foreach (var row in DiffWrapRows(body.Inner))
            if (DiffWrapText(row) is { } text)
                text.TextWrapping = noWrap && row.DataContext is DiffLine line &&
                    body.Scope.Workspace.OwnsDiffLineCopy(body.File, line) ? TextWrapping.NoWrap : TextWrapping.Wrap;
        body.Inner.HorizontalScrollBarVisibility = noWrap ? ScrollBarVisibility.Hidden : ScrollBarVisibility.Disabled;
        if (!noWrap) body.Inner.Offset = default;
    }

    private void InitializeDiffWrapRow(Grid row)
    {
        row.DataContextChanged -= DiffWrapRowContextChanged;
        row.DataContextChanged += DiffWrapRowContextChanged;
        ApplyDiffWrapRow(row);
    }

    private void DiffWrapRowContextChanged(object? sender, EventArgs args)
    {
        if (sender is Grid row) ApplyDiffWrapRow(row);
    }

    private void ApplyDiffWrapRow(Grid row)
    {
        if (DiffWrapText(row) is not { } text) return;
        var inner = row.GetVisualAncestors().OfType<ScrollViewer>().FirstOrDefault(s => s.Name == "DiffUnifiedHorizontal");
        if (_diffNoWrap && inner is not null && EnsureDiffWrapBody(inner) is { } body &&
            row.DataContext is DiffLine line && body.Scope.Workspace.OwnsDiffLineCopy(body.File, line))
            text.TextWrapping = TextWrapping.NoWrap;
        else
            text.TextWrapping = TextWrapping.Wrap;
    }

    private IEnumerable<(DiffWrapBody Body, Grid Row, DiffLine Line, double Top)> VisibleDiffWrapRows()
    {
        foreach (var body in _diffWrapBodies.Values)
        {
            if (!OwnsDiffWrapBody(body)) continue;
            foreach (var row in DiffWrapRows(body.Inner))
            {
                if (row is not { IsEffectivelyVisible: true, IsArrangeValid: true, DataContext: DiffLine { Number.Length: > 0 } line } ||
                    row.Bounds.Height <= 0 || row.TranslatePoint(default, InspectorDiffScroll) is not { } at ||
                    !double.IsFinite(at.Y) || at.Y + row.Bounds.Height <= 0 || at.Y >= InspectorDiffScroll.Viewport.Height ||
                    !body.Scope.Workspace.OwnsDiffLineCopy(body.File, line)) continue;
                yield return (body, row, line, at.Y);
            }
        }
    }

    private void ToggleInspectorDiffWrap(object? sender, RoutedEventArgs args)
    {
        if (!ReferenceEquals(sender, InspectorDiffWrap) || !InspectorDiffWrap.IsEffectivelyVisible ||
            !InspectorDiffWrap.IsEffectivelyEnabled || _diffWrapScope is not { } scope ||
            CurrentDiffWrapScope() != scope || !scope.Window.IsActive || _diffWrapBodies.Count == 0)
            return;

        var first = VisibleDiffWrapRows().OrderBy(row => row.Top).FirstOrDefault();
        if (first.Row is not null)
            _diffWrapAnchor = new(first.Body, first.Row, first.Line, first.Top);
        else
            _diffWrapAnchor = null;
        _diffNoWrap = !_diffNoWrap;
        foreach (var body in _diffWrapBodies.Values.ToArray())
            if (OwnsDiffWrapBody(body)) ApplyDiffWrapBody(body, _diffNoWrap);
        UpdateDiffWrapLabel();
        MirrorDiffWrapBar();
        Dispatcher.UIThread.Post(RestoreDiffWrapAnchor, DispatcherPriority.Loaded);
    }

    private void UpdateDiffWrapLabel()
    {
        var label = UiText.T(_diffNoWrap ? "自动换行" : "关闭自动换行");
        if (!Equals(ToolTip.GetTip(InspectorDiffWrap), label)) ToolTip.SetTip(InspectorDiffWrap, label);
        if (AutomationProperties.GetName(InspectorDiffWrap) != label) AutomationProperties.SetName(InspectorDiffWrap, label);
    }

    // Keep the existing physical text focus over toolbar/scrollbar gestures;
    // ordinary keyboard navigation is unaffected, never refocus a stale row.
    private void KeepDiffWrapSelection(object? sender, FocusChangingEventArgs args)
    {
        if (args.NavigationMethod == NavigationMethod.Pointer && sender is Control control &&
            args.NewFocusedElement is Visual next && (ReferenceEquals(next, control) || control.IsVisualAncestorOf(next)) &&
            args.OldFocusedElement is SelectableTextBlock { CanCopy: true } selected &&
            selected.GetVisualAncestors().OfType<ScrollViewer>().FirstOrDefault(s => s.Name == "DiffUnifiedHorizontal") is { } inner &&
            _diffWrapBodies.TryGetValue(inner, out var body) && OwnsDiffWrapBody(body))
            args.TryCancel();
    }

    private void RestoreDiffWrapAnchor()
    {
        if (_diffWrapAnchor is not { } anchor) return;
        if (!OwnsDiffWrapBody(anchor.Body) || anchor.Body.Scope.Workspace.DeferredDiffPath is not null ||
            !ReferenceEquals(anchor.Row.DataContext, anchor.Line) ||
            !anchor.Body.Inner.IsVisualAncestorOf(anchor.Row))
        {
            _diffWrapAnchor = null;
            return;
        }
        if (!InspectorDiffScroll.IsArrangeValid || !DiffReviewFileList.IsArrangeValid || !anchor.Row.IsArrangeValid ||
            anchor.Row.Bounds.Height <= 0 || anchor.Row.TranslatePoint(default, InspectorDiffScroll) is not { } at ||
            !double.IsFinite(at.Y) || InspectorDiffScroll.Extent.Height + 1 < DiffReviewFileList.Bounds.Height) return;

        var top = Math.Max(anchor.Top, 1 - anchor.Row.Bounds.Height);
        var maximum = Math.Max(0, InspectorDiffScroll.Extent.Height - InspectorDiffScroll.Viewport.Height);
        var next = Math.Clamp(InspectorDiffScroll.Offset.Y + at.Y - top, 0, maximum);
        InspectorDiffScroll.Offset = new Vector(0, next);
        _diffWrapAnchor = null;
        // Retain the original wrapped-layout pixel fallback. The actual
        // logical row is restored by this gesture in both directions.
        if (!_diffNoWrap)
            anchor.Body.Scope.Workspace.SetDiffReadingPosition(anchor.Body.Scope.Reading, next,
                new MainWindowViewModel.DiffReadingAnchor(anchor.Body.File.RelativePath,
                    anchor.Line.Number, anchor.Line.Marker, top));
    }

    private void MirrorDiffWrapBar()
    {
        _mirroringDiffWrapBar = true;
        try
        {
            // Only the first actual visible eligible file owns the fixed
            // bar; distinct file bodies never share horizontal position.
            var body = _diffNoWrap ? VisibleDiffWrapRows().OrderBy(row => row.Top).FirstOrDefault().Body : null;
            var viewport = body?.Inner.Viewport.Width ?? 0;
            var maximum = Math.Max(0, (body?.Inner.Extent.Width ?? 0) - viewport);
            var visible = body is not null && double.IsFinite(viewport) && viewport > 0 &&
                double.IsFinite(maximum) && maximum > 1;
            _diffWrapBarOwner = visible ? body : null;
            InspectorDiffHorizontalBar.IsVisible = visible;
            InspectorDiffHorizontalBar.Maximum = visible ? maximum : 0;
            InspectorDiffHorizontalBar.ViewportSize = visible ? viewport : 0;
            InspectorDiffHorizontalBar.LargeChange = visible ? viewport : 1;
            InspectorDiffHorizontalBar.Value = visible ? Math.Clamp(body!.Inner.Offset.X, 0, maximum) : 0;
        }
        finally { _mirroringDiffWrapBar = false; }
    }

    // The new horizontal host is present in the ordinary template even
    // when wrapping is off-limits (static, clipped or provisional rows).
    // Preserve the existing vertical user-input cancellation on exactly
    // that current mounted diff, without granting wrap ownership.
    private bool IsCurrentDiffWrapWheelSource(ScrollViewer viewer) =>
        viewer.Name == "DiffUnifiedHorizontal" && viewer.IsAttachedToVisualTree() && viewer.IsEffectivelyVisible &&
        _workspace is { CurrentDiffReadingScope: not null } vm && ReferenceEquals(DataContext, vm) &&
        viewer.DataContext is DiffFileGroupViewModel { IsExpanded: true, IsShown: true } file &&
        vm.InspectorDiffFiles.Any(item => ReferenceEquals(item, file)) &&
        viewer.GetVisualAncestors().OfType<StackPanel>().FirstOrDefault(row => row.Name == "DiffChangeFileRow") is { } container &&
        ReferenceEquals(container.DataContext, file) && DiffReviewFileList.IsVisualAncestorOf(container) &&
        ReferenceEquals(TopLevel.GetTopLevel(viewer), TopLevel.GetTopLevel(this));
}
