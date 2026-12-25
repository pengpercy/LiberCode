using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Controls;
using LiberCode.Core.Preview;
using LiberCode.ViewModels;

namespace LiberCode.Views;

public partial class RightPanelTabs
{
    private sealed record SourceWrapOwner(MainWindowViewModel Workspace,
        MainWindowViewModel.FileViewportKey Key, InlineFileReference File, string Source);
    private sealed record SourceWrapAnchor(SourceWrapOwner Owner, int Number, double RelativeY);

    private SourceWrapOwner? _sourceWrapOwner;
    private SourceWrapAnchor? _sourceWrapAnchor;
    private bool _sourceNoWrap;
    private bool _mirroringSourceScrollbar;
    private SourceWrapOwner? _sourceScrollbarGestureOwner;
    private IPointer? _sourceScrollbarPointer;

    private void WireInspectorSourceWrap()
    {
        InspectorFileViewport.LayoutUpdated += (_, _) =>
        {
            RefreshInspectorSourceWrap();
            RestoreSourceWrapAnchor();
            if (_sourceNoWrap) MirrorSourceScrollbar();
        };
        // A later explicit read/navigation gesture wins over a pending
        // mode-change anchor; never move the reader back after new input.
        InspectorFileViewport.AddHandler(PointerPressedEvent, (_, _) => _sourceWrapAnchor = null,
            RoutingStrategies.Tunnel, handledEventsToo: true);
        InspectorFileViewport.AddHandler(PointerWheelChangedEvent, (_, _) => _sourceWrapAnchor = null,
            RoutingStrategies.Tunnel, handledEventsToo: true);
        InspectorSourceFind.PropertyChanged += (_, change) =>
        {
            if (change.Property == TextBox.TextProperty) _sourceWrapAnchor = null;
        };
        InspectorSourceHorizontal.ScrollChanged += (_, change) =>
        {
            if (ReferenceEquals(change.Source, InspectorSourceHorizontal)) MirrorSourceScrollbar();
        };
        InspectorSourceHorizontalBar.ValueChanged += (_, _) =>
        {
            if (_mirroringSourceScrollbar || !_sourceNoWrap || !InspectorSourceHorizontalBar.IsEffectivelyVisible ||
                _sourceWrapOwner is not { } owner || !OwnsSourceWrap(owner) ||
                (_sourceScrollbarPointer is not null && !ReferenceEquals(owner, _sourceScrollbarGestureOwner)) ||
                !double.IsFinite(InspectorSourceHorizontalBar.Value)) return;
            InspectorSourceHorizontal.Offset = new Vector(InspectorSourceHorizontalBar.Value, 0);
        };
        InspectorSourceHorizontalBar.AddHandler(PointerPressedEvent, (_, e) =>
        {
            if (e.GetCurrentPoint(InspectorSourceHorizontalBar).Properties.IsLeftButtonPressed)
            {
                _sourceScrollbarPointer = e.Pointer;
                _sourceScrollbarGestureOwner = _sourceWrapOwner;
            }
        }, RoutingStrategies.Tunnel, handledEventsToo: true);
        InspectorSourceHorizontalBar.AddHandler(PointerReleasedEvent, (_, e) => EndSourceScrollbarGesture(e.Pointer),
            RoutingStrategies.Bubble, handledEventsToo: true);
        InspectorSourceHorizontalBar.AddHandler(PointerCaptureLostEvent, (_, e) => EndSourceScrollbarGesture(e.Pointer),
            RoutingStrategies.Bubble, handledEventsToo: true);
        DetachedFromVisualTree += (_, _) => RetireInspectorSourceWrap();
        DataContextChanged += (_, _) => RetireInspectorSourceWrap();
    }

    private void EndSourceScrollbarGesture(IPointer pointer)
    {
        if (ReferenceEquals(pointer, _sourceScrollbarPointer))
        {
            _sourceScrollbarPointer = null;
            _sourceScrollbarGestureOwner = null;
        }
    }

    private SourceWrapOwner? CurrentSourceWrapOwner() =>
        _workspace is { CanUseInspectorSourceWrap: true, InspectorSelectableSource: { } source } vm &&
        CurrentSourceViewport() is { } current && PreviewFileFormat.Classify(current.File.FullPath) == PreviewFileKind.Text &&
        this.IsAttachedToVisualTree() && FileLines.IsAttachedToVisualTree() && FileLines.IsEffectivelyVisible &&
        InspectorFileViewport.IsEffectivelyVisible
            ? new(vm, current.Key, current.File, source) : null;

    private static bool SameSourceWrap(SourceWrapOwner first, SourceWrapOwner second) =>
        ReferenceEquals(first.Workspace, second.Workspace) && ReferenceEquals(first.File, second.File) &&
        ReferenceEquals(first.Source, second.Source) && MainWindowViewModel.SameSourceViewport(first.Key, second.Key);

    private bool OwnsSourceWrap(SourceWrapOwner owner) => ReferenceEquals(owner, _sourceWrapOwner) &&
        CurrentSourceWrapOwner() is { } current && SameSourceWrap(owner, current);

    private void RefreshInspectorSourceWrap()
    {
        var current = CurrentSourceWrapOwner();
        if (current is { } next && _sourceWrapOwner is { } prior && _sourceNoWrap &&
            !SameSourceWrap(prior, next) && ReferenceEquals(prior.Workspace, next.Workspace) &&
            ReferenceEquals(prior.File, next.File) && MainWindowViewModel.SameSourceViewport(prior.Key, next.Key) &&
            next.Workspace.IsPublishingObservedSourceAppend(next.File, prior.Source, next.Source))
        {
            // Only this accepted same-owner append carries the reader's existing
            // presentation mode forward. Pending anchors and the old thumb
            // gesture cannot grant authority over a replacement source.
            _sourceWrapOwner = next;
            _sourceWrapAnchor = null;
            // Keep a held pointer only as a cancellation sentinel until its
            // existing release/capture-lost event, never as a current owner.
            _sourceScrollbarGestureOwner = null;
            ApplySourceWrap();
            return;
        }
        if (current is null || (_sourceWrapOwner is { } previous && !SameSourceWrap(previous, current)))
            RetireInspectorSourceWrap();
        if (current is null) return;
        if (_sourceWrapOwner is null)
        {
            _sourceWrapOwner = current;
            InspectorSourceWrap.IsVisible = true;
            ApplySourceWrap();
        }
    }

    private void RetireInspectorSourceWrap()
    {
        if (_sourceWrapOwner is null && !_sourceNoWrap && !InspectorSourceWrap.IsVisible) return;
        _sourceWrapOwner = null;
        _sourceWrapAnchor = null;
        _sourceNoWrap = false;
        InspectorSourceWrap.IsVisible = false;
        ApplySourceWrap();
    }

    private IEnumerable<FindTextBlock> SourceWrapRows() => FileLines.GetVisualDescendants().OfType<FindTextBlock>()
        .Where(row => row.IsSourceLine && row.DataContext is InspectorFileLine { Number: > 0 });

    private void SourceWrapRowLoaded(object? sender, RoutedEventArgs args)
    {
        if (sender is FindTextBlock { IsSourceLine: true } row)
        {
            row.TextWrapping = _sourceNoWrap && _sourceWrapOwner is { } owner && OwnsSourceWrap(owner)
                ? TextWrapping.NoWrap : TextWrapping.Wrap;
            ApplyInspectorSourceSyntax(row);
        }
    }

    private void ToggleInspectorSourceWrap(object? sender, RoutedEventArgs args)
    {
        if (!ReferenceEquals(sender, InspectorSourceWrap) || !InspectorSourceWrap.IsEffectivelyVisible ||
            !InspectorSourceWrap.IsEffectivelyEnabled || _sourceViewportPending ||
            _sourceWrapOwner is not { } owner || !OwnsSourceWrap(owner)) return;

        // Retain the first visible logical row and its position in the outer
        // viewport instead of keeping the old wrapping layout's pixel offset.
        var anchor = SourceWrapRows().Select(row => (Row: row, Y: row.TranslatePoint(default, InspectorFileViewport)?.Y))
            .Where(item => item.Y is { } y && double.IsFinite(y) &&
                y + item.Row.Bounds.Height > 0 && y < InspectorFileViewport.Viewport.Height)
            .OrderBy(item => item.Y).FirstOrDefault();
        if (anchor.Row?.DataContext is InspectorFileLine line && anchor.Y is { } relative)
            _sourceWrapAnchor = new(owner, line.Number, relative);
        else
            _sourceWrapAnchor = null;

        _sourceNoWrap = !_sourceNoWrap;
        ApplySourceWrap();
        Dispatcher.UIThread.Post(RestoreSourceWrapAnchor, DispatcherPriority.Loaded);
    }

    private void ApplySourceWrap()
    {
        foreach (var row in SourceWrapRows())
            row.TextWrapping = _sourceNoWrap ? TextWrapping.NoWrap : TextWrapping.Wrap;
        InspectorSourceHorizontal.HorizontalScrollBarVisibility = _sourceNoWrap
            ? ScrollBarVisibility.Hidden : ScrollBarVisibility.Disabled;
        if (!_sourceNoWrap) InspectorSourceHorizontal.Offset = default;
        var label = UiText.T(_sourceNoWrap ? "自动换行" : "关闭自动换行");
        ToolTip.SetTip(InspectorSourceWrap, label);
        AutomationProperties.SetName(InspectorSourceWrap, label);
        MirrorSourceScrollbar();
    }

    private void RestoreSourceWrapAnchor()
    {
        if (_sourceWrapAnchor is not { } pending) return;
        if (_sourceViewportPending || !OwnsSourceWrap(pending.Owner))
        {
            _sourceWrapAnchor = null;
            return;
        }
        if (!InspectorFileViewport.IsArrangeValid || !FileLines.IsArrangeValid ||
            SourceWrapRows().SingleOrDefault(row => row.DataContext is InspectorFileLine line && line.Number == pending.Number) is not { IsArrangeValid: true } target ||
            target.TranslatePoint(default, InspectorFileViewport) is not { } point ||
            target.Bounds.Height <= 0 || !double.IsFinite(point.Y) ||
            InspectorFileViewport.Extent.Height + 1 < FileLines.Bounds.Height) return;
        var y = Math.Max(pending.RelativeY, 1 - target.Bounds.Height);
        var maximum = Math.Max(0, InspectorFileViewport.Extent.Height - InspectorFileViewport.Viewport.Height);
        var next = Math.Clamp(InspectorFileViewport.Offset.Y + point.Y - y, 0, maximum);
        InspectorFileViewport.Offset = new Vector(0, next);
        _sourceWrapAnchor = null;
        // Only remember offsets from the original wrapped layout.
        if (!_sourceNoWrap && string.IsNullOrEmpty(pending.Owner.File.LineRange))
            pending.Owner.Workspace.SetSourceViewport(pending.Owner.Key, next);
        MirrorSourceScrollbar();
    }

    private void MirrorSourceScrollbar()
    {
        _mirroringSourceScrollbar = true;
        try
        {
            var viewport = InspectorSourceHorizontal.Viewport.Width;
            var maximum = Math.Max(0, InspectorSourceHorizontal.Extent.Width - viewport);
            var visible = _sourceNoWrap && _sourceWrapOwner is { } owner && OwnsSourceWrap(owner) &&
                double.IsFinite(viewport) && viewport > 0 && double.IsFinite(maximum) && maximum > 1;
            InspectorSourceHorizontalBar.IsVisible = visible;
            InspectorSourceHorizontalBar.Maximum = visible ? maximum : 0;
            InspectorSourceHorizontalBar.ViewportSize = visible ? viewport : 0;
            InspectorSourceHorizontalBar.LargeChange = visible ? viewport : 1;
            InspectorSourceHorizontalBar.Value = visible ? Math.Clamp(InspectorSourceHorizontal.Offset.X, 0, maximum) : 0;
        }
        finally { _mirroringSourceScrollbar = false; }
    }
}
