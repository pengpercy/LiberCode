using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.ViewModels;

namespace LiberCode.Views;

public partial class RightPanelTabs
{
    private sealed record InspectorRasterExpandOffer(MainWindowViewModel Workspace, InlineFileReference File,
        Bitmap Image, string Checkout, long Visit, Window Host, Button Action);
    private InspectorRasterExpandOffer? _inspectorRasterExpand;
    private CancellationTokenSource? _inspectorRasterDialogLifetime;

    private void WireInspectorRasterSnapshotDialog()
    {
        InspectorRasterFitImage.LayoutUpdated += (_, _) =>
        {
            if (_inspectorRasterExpand is { } offer) PlaceInspectorRasterExpand(offer);
        };
        InspectorRasterFitImage.PropertyChanged += (_, change) =>
        {
            if (change.Property == Image.SourceProperty) RefreshInspectorRasterExpand();
        };
        InspectorRasterFitHost.PropertyChanged += (_, change) =>
        {
            if (change.Property != Visual.IsVisibleProperty) return;
            if (!InspectorRasterFitHost.IsVisible) RetireInspectorRasterExpand();
            else RefreshInspectorRasterExpand();
        };
    }

    private bool RasterFitIsCurrent(MainWindowViewModel workspace, Bitmap image) =>
        RasterZoomSurfaceIsCurrent(workspace) && InspectorRasterFitHost.IsVisible &&
        InspectorRasterFitImage.IsAttachedToVisualTree() && InspectorRasterFitImage.IsEffectivelyVisible &&
        ReferenceEquals(InspectorRasterFitImage.Source, image) && ReferenceEquals(workspace.InspectorImage, image);

    private bool OwnsInspectorRasterExpand(InspectorRasterExpandOffer offer) =>
        ReferenceEquals(_inspectorRasterExpand, offer) &&
        RasterFitIsCurrent(offer.Workspace, offer.Image) &&
        ReferenceEquals(TopLevel.GetTopLevel(this), offer.Host) &&
        offer.Workspace.ComposerDraftVisit == offer.Visit &&
        string.Equals(offer.Workspace.InspectorViewportCheckout, offer.Checkout, StringComparison.Ordinal) &&
        ReferenceEquals(offer.Workspace.ActiveInspectorFile, offer.File) &&
        InspectorRasterOpenLayer.Children.Contains(offer.Action);

    private void RefreshInspectorRasterExpand()
    {
        if (_inspectorRasterExpand is { } current)
        {
            if (OwnsInspectorRasterExpand(current))
            {
                PlaceInspectorRasterExpand(current);
                return;
            }
            RetireInspectorRasterExpand();
        }
        if (_workspace is not { } workspace || workspace.ActiveInspectorFile is not { } file ||
            workspace.InspectorImage is not { } image || TopLevel.GetTopLevel(this) is not Window host ||
            !RasterFitIsCurrent(workspace, image)) return;

        // Fresh control per exact owner. A click queued on an old image
        // cannot resolve the new file or reuse its action on a later visit.
        // Transparent overlay is arranged on a Canvas and does not measure
        // or resize the original Image; normal fitted layout stays intact.
        var button = new Button
        {
            Name = "InspectorRasterOpenSnapshot", Background = Brushes.Transparent, BorderThickness = new Thickness(0),
            Padding = new Thickness(0), MinWidth = 0, MinHeight = 0, IsVisible = false,
            Cursor = new Cursor(StandardCursorType.Hand),
            Template = new FuncControlTemplate<Button>((_, _) => new Border { Background = Brushes.Transparent })
        };
        var label = UiText.IsEnglish ? "Open decoded image preview" : "打开解码图片预览";
        AutomationProperties.SetName(button, label);
        ToolTip.SetTip(button, label);
        var offer = new InspectorRasterExpandOffer(workspace, file, image, workspace.InspectorViewportCheckout,
            workspace.ComposerDraftVisit, host, button);
        _inspectorRasterExpand = offer;
        button.Click += OpenInspectorRasterSnapshot;
        InspectorRasterOpenLayer.Children.Add(button);
        InspectorRasterOpenLayer.IsVisible = true;
        PlaceInspectorRasterExpand(offer);
    }

    private void PlaceInspectorRasterExpand(InspectorRasterExpandOffer offer)
    {
        if (!OwnsInspectorRasterExpand(offer))
        {
            if (ReferenceEquals(_inspectorRasterExpand, offer)) RetireInspectorRasterExpand();
            return;
        }
        var bounds = InspectorRasterFitImage.Bounds;
        var visible = double.IsFinite(bounds.X) && double.IsFinite(bounds.Y) &&
            double.IsFinite(bounds.Width) && double.IsFinite(bounds.Height) &&
            bounds.Width > 0 && bounds.Height > 0;
        if (offer.Action.IsVisible != visible) offer.Action.IsVisible = visible;
        if (!visible) return;
        if (offer.Action.Width != bounds.Width) offer.Action.Width = bounds.Width;
        if (offer.Action.Height != bounds.Height) offer.Action.Height = bounds.Height;
        if (Canvas.GetLeft(offer.Action) != bounds.X) Canvas.SetLeft(offer.Action, bounds.X);
        if (Canvas.GetTop(offer.Action) != bounds.Y) Canvas.SetTop(offer.Action, bounds.Y);
    }

    private void RetireInspectorRasterExpand()
    {
        var offer = _inspectorRasterExpand;
        _inspectorRasterExpand = null;
        _inspectorRasterDialogLifetime?.Cancel();
        InspectorRasterOpenLayer.IsVisible = false;
        if (offer is null) return;
        offer.Action.Click -= OpenInspectorRasterSnapshot;
        InspectorRasterOpenLayer.Children.Remove(offer.Action);
    }

    private async void OpenInspectorRasterSnapshot(object? sender, RoutedEventArgs args)
    {
        if (_inspectorRasterDialogLifetime is not null || _inspectorRasterExpand is not { } offer ||
            !ReferenceEquals(sender, offer.Action) || !offer.Action.IsEffectivelyVisible ||
            !offer.Action.IsEffectivelyEnabled || !offer.Action.IsAttachedToVisualTree() ||
            !offer.Host.IsActive || !ReferenceEquals(TopLevel.GetTopLevel(offer.Action), offer.Host) ||
            !OwnsInspectorRasterExpand(offer)) return;
        args.Handled = true;
        using var lifetime = new CancellationTokenSource();
        _inspectorRasterDialogLifetime = lifetime;
        void HostClosed(object? _, EventArgs __) => lifetime.Cancel();
        offer.Host.Closed += HostClosed;
        try
        {
            using var snapshot = CloneInspectorRasterPixels(offer.Image);
            // The independently owned snapshot has no file or URL callback,
            // and invalidation never touches the original VM's bitmap.
            if (snapshot is null || lifetime.IsCancellationRequested || !OwnsInspectorRasterExpand(offer)) return;
            await ImagePreviewWindow.ShowReadOnlySnapshotAsync(offer.Host, snapshot, offer.File.FileName, lifetime.Token);
        }
        finally
        {
            offer.Host.Closed -= HostClosed;
            if (ReferenceEquals(_inspectorRasterDialogLifetime, lifetime)) _inspectorRasterDialogLifetime = null;
        }
    }

    private static Bitmap? CloneInspectorRasterPixels(Bitmap image)
    {
        WriteableBitmap? copy = null;
        try
        {
            // Native inspector decode is already capped at 1024 per axis.
            // Read current pixels into independent bounded storage without
            // encoding, decoding, opening a stream or resolving any path.
            var size = image.PixelSize;
            if (size.Width is < 1 or > 1024 || size.Height is < 1 or > 1024) return null;
            copy = new WriteableBitmap(size, new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul);
            using (var pixels = copy.Lock()) image.CopyPixels(pixels);
            return copy;
        }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException or NotSupportedException)
        {
            copy?.Dispose();
            return null;
        }
    }
}
