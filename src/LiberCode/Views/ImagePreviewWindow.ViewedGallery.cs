using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using LiberCode.Helpers;
using LiberCode.ViewModels;

namespace LiberCode.Views;

public partial class ImagePreviewWindow
{
    internal readonly record struct ViewedFrame(string Name, Bitmap Bitmap);
    private ViewedFrame[]? _viewedGallery;
    private int _viewedGalleryIndex;

    internal static async Task ShowViewedGalleryAsync(Window owner, ViewedFrame[] frames, int selected, CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested || !owner.IsVisible || frames.Length is 0 or > 32 || (uint)selected >= (uint)frames.Length)
            return;
        // Only caller-owned cached previews are supplied; this viewer has no
        // callbacks capable of reopening an attachment or resolving a path.
        var snapshot = frames.ToArray();
        var start = snapshot[selected];
        var window = new ImagePreviewWindow(start.Bitmap, start.Name, () => null, () => null, readOnly: true)
        {
            _viewedGallery = snapshot
        };
        window.ViewedGalleryTools.IsVisible = snapshot.Length > 1;
        window.ShowViewedGalleryFrame(selected);
        window.ApplyInitialWindowSize(owner);
        DesktopWindowPlacement.Prepare(window, DesktopWindowPlacement.Kind.ImagePreview, owner);
        using var closeOnOwnerChange = cancellationToken.Register(() =>
            Dispatcher.UIThread.Post(() =>
            {
                if (window.IsVisible) window.Close();
            }));
        if (!cancellationToken.IsCancellationRequested) await window.ShowDialog(owner);
    }

    private void ShowViewedGalleryFrame(int index)
    {
        if (_viewedGallery is not { } frames || (uint)index >= (uint)frames.Length) return;
        var current = frames[index];
        var name = string.IsNullOrWhiteSpace(current.Name) ? UiText.T("图片") : current.Name;
        _viewedGalleryIndex = index;
        Title = name;
        TitleRun.Text = name;
        DimensionsRun.Text = $"   {current.Bitmap.PixelSize.Width} × {current.Bitmap.PixelSize.Height}";
        Viewer.Source = current.Bitmap;
        Viewer.FitToView();
        ViewedGalleryCounter.Text = $"{index + 1}/{frames.Length}";
        PreviousViewedGalleryImage.IsEnabled = index > 0;
        NextViewedGalleryImage.IsEnabled = index + 1 < frames.Length;
        UpdateReadout();
    }

    private bool HandleViewedGalleryKey(KeyEventArgs e)
    {
        if (_viewedGallery is not { Length: > 1 } || e.KeyModifiers != KeyModifiers.None ||
            e.Key is not (Key.Left or Key.Right)) return false;
        ShowViewedGalleryFrame(_viewedGalleryIndex + (e.Key == Key.Left ? -1 : 1));
        e.Handled = true;
        return true;
    }

    private void OnPreviousViewedGalleryImage(object? sender, RoutedEventArgs e) =>
        ShowViewedGalleryFrame(_viewedGalleryIndex - 1);

    private void OnNextViewedGalleryImage(object? sender, RoutedEventArgs e) =>
        ShowViewedGalleryFrame(_viewedGalleryIndex + 1);
}
