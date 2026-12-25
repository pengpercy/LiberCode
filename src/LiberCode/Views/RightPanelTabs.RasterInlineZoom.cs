using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Controls;
using LiberCode.ViewModels;

namespace LiberCode.Views;

public partial class RightPanelTabs
{
    private sealed record InspectorRasterZoomOwner(MainWindowViewModel Workspace,
        InlineFileReference File, Bitmap Image, long Visit, string Checkout, Window Window,
        ZoomImageCanvas Canvas);

    private InspectorRasterZoomOwner? _inspectorRasterZoom;
    private Visual[] _rasterVisibilityAncestors = [];
    private long _rasterVisibilityGeneration;

    private void WireInspectorRasterZoom()
    {
        WireInspectorRasterSnapshotDialog();
        // An ancestor may hide a retained Files surface without detaching it.
        // Observe the actual visual chain using Avalonia's public properties.
        InspectorFileViewport.AttachedToVisualTree += (_, _) => StartInspectorRasterVisibilityWatch();
        InspectorFileViewport.DetachedFromVisualTree += (_, _) =>
        {
            StopInspectorRasterVisibilityWatch();
            RetireInspectorRasterZoom();
            InspectorRasterZoomToolbar.IsVisible = false;
        };
    }

    private void StartInspectorRasterVisibilityWatch()
    {
        StopInspectorRasterVisibilityWatch();
        if (!this.IsAttachedToVisualTree() || !InspectorFileViewport.IsAttachedToVisualTree() ||
            _workspace is null || !ReferenceEquals(DataContext, _workspace))
        {
            RefreshInspectorRasterZoomAvailability();
            return;
        }
        var ancestors = InspectorFileViewport.GetVisualAncestors().Prepend(InspectorFileViewport).Distinct().ToArray();
        if (!ancestors.Contains(this)) return;
        _rasterVisibilityAncestors = ancestors;
        foreach (var visual in ancestors) visual.PropertyChanged += InspectorRasterAncestorVisibilityChanged;
        RefreshInspectorRasterZoomAvailability();
        QueueInspectorRasterVisibilityRefresh();
    }

    private void StopInspectorRasterVisibilityWatch()
    {
        RetireInspectorRasterExpand();
        ++_rasterVisibilityGeneration;
        foreach (var visual in _rasterVisibilityAncestors) visual.PropertyChanged -= InspectorRasterAncestorVisibilityChanged;
        _rasterVisibilityAncestors = [];
    }

    private void InspectorRasterAncestorVisibilityChanged(object? sender, AvaloniaPropertyChangedEventArgs change)
    {
        if (change.Property != Visual.IsVisibleProperty || sender is not Visual visual ||
            !_rasterVisibilityAncestors.Contains(visual)) return;
        if (!visual.IsVisible)
        {
            // This property notification may precede effective visibility.
            // Retire the borrowed image now, never wait for deferred layout.
            ++_rasterVisibilityGeneration;
            RetireInspectorRasterExpand();
            RetireInspectorRasterZoom();
            InspectorRasterZoomToolbar.IsVisible = false;
            return;
        }
        QueueInspectorRasterVisibilityRefresh();
    }

    private void QueueInspectorRasterVisibilityRefresh()
    {
        var generation = ++_rasterVisibilityGeneration;
        Dispatcher.UIThread.Post(() =>
        {
            if (generation != _rasterVisibilityGeneration || _rasterVisibilityAncestors.Length == 0 ||
                !this.IsAttachedToVisualTree() || !InspectorFileViewport.IsAttachedToVisualTree()) return;
            RefreshInspectorRasterZoomAvailability();
        }, DispatcherPriority.Loaded);
    }

    private bool RasterZoomSurfaceIsCurrent(MainWindowViewModel workspace) =>
        ReferenceEquals(_workspace, workspace) && ReferenceEquals(DataContext, workspace) &&
        workspace.CanUseInspectorRasterZoom && this.IsAttachedToVisualTree() && IsEffectivelyVisible &&
        InspectorFileViewport.IsAttachedToVisualTree() && InspectorFileViewport.IsEffectivelyVisible &&
        _rasterVisibilityAncestors.Length != 0 && _rasterVisibilityAncestors.All(visual => visual.IsVisible) &&
        TopLevel.GetTopLevel(this) is Window { IsVisible: true };

    private bool OwnsInspectorRasterZoom(InspectorRasterZoomOwner owner) =>
        ReferenceEquals(_inspectorRasterZoom, owner) &&
        RasterZoomSurfaceIsCurrent(owner.Workspace) &&
        ReferenceEquals(TopLevel.GetTopLevel(this), owner.Window) &&
        owner.Workspace.ComposerDraftVisit == owner.Visit &&
        string.Equals(owner.Workspace.InspectorViewportCheckout, owner.Checkout, StringComparison.Ordinal) &&
        ReferenceEquals(owner.Workspace.ActiveInspectorFile, owner.File) &&
        ReferenceEquals(owner.Workspace.InspectorImage, owner.Image) &&
        ReferenceEquals(owner.Canvas.Source, owner.Image) && owner.Canvas.IsAttachedToVisualTree() &&
        owner.Canvas.IsEffectivelyVisible && InspectorRasterZoomHost.Children.Contains(owner.Canvas) &&
        ReferenceEquals(TopLevel.GetTopLevel(owner.Canvas), owner.Window);

    private void ObserveInspectorRasterZoom(string? property)
    {
        if (_inspectorRasterExpand is { } expand && !OwnsInspectorRasterExpand(expand))
            RetireInspectorRasterExpand();
        // Back can retain InspectorImage. A new route/visit or hidden surface
        // must still drop the borrowed bitmap and the old gesture owner now.
        if (property is null or nameof(MainWindowViewModel.ActiveInspectorFile)
            or nameof(MainWindowViewModel.InspectorImage)
            or nameof(MainWindowViewModel.InspectorImageNaturalDimensions)
            or nameof(MainWindowViewModel.HasInspectorImageNaturalDimensions)
            or nameof(MainWindowViewModel.ActiveThread) or nameof(MainWindowViewModel.DraftProject)
            or nameof(MainWindowViewModel.ComposerDraftVisit)
            or nameof(MainWindowViewModel.IsViewingNativeAgent)
            or nameof(MainWindowViewModel.ActiveRightPanelTab) or nameof(MainWindowViewModel.IsFilesTab)
            or nameof(MainWindowViewModel.IsRightPanelOpen) or nameof(MainWindowViewModel.IsFileViewerVisible)
            or nameof(MainWindowViewModel.IsInspectorTextEditing)
            or nameof(MainWindowViewModel.IsOverlayOpen) or nameof(MainWindowViewModel.IsSettingsOpen)
            or nameof(MainWindowViewModel.IsModelPickerOpen))
        {
            RetireInspectorRasterZoom();
            RefreshInspectorRasterZoomAvailability();
        }
        else if (_inspectorRasterZoom is { } owner && !OwnsInspectorRasterZoom(owner))
        {
            RetireInspectorRasterZoom();
            RefreshInspectorRasterZoomAvailability();
        }
    }

    private void RefreshInspectorRasterZoomAvailability()
    {
        if (_inspectorRasterZoom is { } owner && !OwnsInspectorRasterZoom(owner))
            RetireInspectorRasterZoom();
        InspectorRasterZoomToolbar.IsVisible = _workspace is { } workspace && RasterZoomSurfaceIsCurrent(workspace);
        if (_inspectorRasterZoom is null)
            InspectorRasterZoomReadout.Text = UiText.T("适应");
        RefreshInspectorRasterExpand();
    }

    private void ChangeInspectorRasterZoom(object? sender, RoutedEventArgs args)
    {
        if (sender is not Button { IsEffectivelyEnabled: true, IsEffectivelyVisible: true } button ||
            !InspectorRasterZoomToolbar.IsVisualAncestorOf(button) ||
            _workspace is not { } workspace || !RasterZoomSurfaceIsCurrent(workspace) ||
            !ReferenceEquals(TopLevel.GetTopLevel(button), TopLevel.GetTopLevel(this))) return;

        var fit = ReferenceEquals(button, InspectorRasterFit);
        var actual = ReferenceEquals(button, InspectorRasterActualPreview);
        var zoomIn = ReferenceEquals(button, InspectorRasterZoomIn);
        var zoomOut = ReferenceEquals(button, InspectorRasterZoomOut);
        if (!fit && !actual && !zoomIn && !zoomOut) return;
        if (fit)
        {
            RetireInspectorRasterZoom();
            return;
        }

        if (_inspectorRasterZoom is { } current)
        {
            if (!OwnsInspectorRasterZoom(current))
            {
                RetireInspectorRasterZoom();
                return;
            }
            if (actual) current.Canvas.ActualSize();
            else current.Canvas.ZoomBy(zoomIn ? 1.25 : 1.0 / 1.25);
            return;
        }

        if (workspace.ActiveInspectorFile is not { } file || workspace.InspectorImage is not { } image ||
            TopLevel.GetTopLevel(this) is not Window window ||
            !ReferenceEquals(InspectorRasterFitImage.Source, image) || !InspectorRasterFitImage.IsEffectivelyVisible ||
            image.PixelSize.Width <= 0 || image.PixelSize.Height <= 0) return;

        // Seed the inline magnifier from the *actual* original Image fit,
        // not the popup canvas's deliberately different full-window padding.
        var baseline = Math.Min(InspectorRasterFitImage.Bounds.Width / image.PixelSize.Width,
            InspectorRasterFitImage.Bounds.Height / image.PixelSize.Height);
        if (!double.IsFinite(baseline) || baseline <= 0) return;

        var canvas = new ZoomImageCanvas { Name = "InspectorRasterZoomCanvas", Source = image };
        var owner = new InspectorRasterZoomOwner(workspace, file, image, workspace.ComposerDraftVisit,
            workspace.InspectorViewportCheckout, window, canvas);
        // A fresh canvas per visit cannot inherit an old pointer drag or offset.
        // The VM owns this bitmap; neither this canvas nor retirement disposes it.
        canvas.ActualSize();
        if (!actual) canvas.ZoomBy(baseline * (zoomIn ? 1.25 : 1.0 / 1.25));
        canvas.ViewChanged += UpdateInspectorRasterZoomReadout;
        InspectorRasterZoomHost.Children.Add(canvas);
        InspectorRasterFitHost.IsVisible = false;
        InspectorRasterZoomHost.IsVisible = true;
        _inspectorRasterZoom = owner;
        if (!OwnsInspectorRasterZoom(owner)) RetireInspectorRasterZoom();
        else UpdateInspectorRasterZoomReadout();
    }

    private void UpdateInspectorRasterZoomReadout()
    {
        if (_inspectorRasterZoom is not { } owner || !OwnsInspectorRasterZoom(owner)) return;
        InspectorRasterZoomReadout.Text = Math.Round(owner.Canvas.Zoom * 100).ToString(CultureInfo.CurrentCulture) + "%";
    }

    private void RetireInspectorRasterZoom()
    {
        var owner = _inspectorRasterZoom;
        _inspectorRasterZoom = null;
        if (owner is not null)
        {
            owner.Canvas.ViewChanged -= UpdateInspectorRasterZoomReadout;
            // Source is cleared before detaching and before the VM can dispose
            // its previous bitmap on the dispatcher. The hidden/default Image
            // uses its original binding, unchanged.
            owner.Canvas.Source = null;
            InspectorRasterZoomHost.Children.Remove(owner.Canvas);
        }
        InspectorRasterZoomHost.IsVisible = false;
        InspectorRasterFitHost.IsVisible = true;
        InspectorRasterZoomReadout.Text = UiText.T("适应");
    }
}
