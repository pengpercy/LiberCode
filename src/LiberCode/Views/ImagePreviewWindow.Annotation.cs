using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using LiberCode.Controls;
using LiberCode.ViewModels;

namespace LiberCode.Views;

public partial class ImagePreviewWindow
{
    private Func<int, int, Point[][], CancellationToken, Task<Bitmap?>>? _commitInk;
    private CancellationTokenSource? _inkLifetime;
    private ContextMenu? _nonEditingMenu;
    private Bitmap? _savedInkBitmap;
    private bool _inkSaving, _inkEnterHeld;

    internal void ConfigureDraftInk(Func<int, int, Point[][], CancellationToken, Task<Bitmap?>>? commit)
    {
        if (_readOnly || commit is null || Viewer.Source?.PixelSize is not { Width: > 0 and <= DraftImageInk.MaximumAxis,
            Height: > 0 and <= DraftImageInk.MaximumAxis } pixels ||
            (long)pixels.Width * pixels.Height > DraftImageInk.MaximumPixels) return;
        _commitInk = commit;
        DrawImageButton.IsVisible = true;
        Viewer.InkGestureFinished += FinishInkGesture;
        var lifetime = new CancellationTokenSource();
        _inkLifetime = lifetime;
        Closed += (_, _) =>
        {
            lifetime.Cancel();
            lifetime.Dispose();
            Viewer.SetInk(null);
            Viewer.Source = null;
            _savedInkBitmap?.Dispose();
        };
    }

    private void BeginDraftInk(object? sender, RoutedEventArgs e)
    {
        if (_commitInk is null || Viewer.Ink is not null) return;
        _nonEditingMenu = Viewer.ContextMenu;
        Viewer.ContextMenu = null;
        Viewer.SetInk(new DraftImageInk());
        AutomationProperties.SetName(Viewer, UiText.T("在图片上绘制") + ": " + _suggestedName);
        ImageViewerTools.IsVisible = false;
        ImageAnnotationTools.IsVisible = true;
        DraftInkError.IsVisible = false;
        SetDraftInkTool(false);
        ImageInkPen.Focus();
    }

    private void ChooseDraftInkPen(object? sender, RoutedEventArgs e) => SetDraftInkTool(false);
    private void ChooseDraftInkEraser(object? sender, RoutedEventArgs e) => SetDraftInkTool(true);

    private void SetDraftInkTool(bool erase)
    {
        if (_inkSaving || Viewer.Ink is null) return;
        Viewer.EraseInk = erase;
        ImageInkPen.Classes.Set("on", !erase);
        ImageInkErase.Classes.Set("on", erase);
        ImageInkDone.IsEnabled = Viewer.Ink.HasStrokes;
    }

    private void FinishInkGesture()
    {
        if (Viewer.Ink is null || _inkSaving) return;
        ImageInkDone.IsEnabled = Viewer.Ink.HasStrokes;
        if (ImageInkDone.IsEnabled) ImageInkDone.Focus();
        else if (Viewer.EraseInk) ImageInkErase.Focus();
    }

    private void CancelDraftInk(object? sender, RoutedEventArgs e)
    {
        if (!_inkSaving) LeaveDraftInk();
    }

    private void LeaveDraftInk()
    {
        Viewer.SetInk(null);
        Viewer.ContextMenu = _nonEditingMenu;
        _nonEditingMenu = null;
        AutomationProperties.SetName(Viewer, "");
        ImageAnnotationTools.IsVisible = false;
        ImageViewerTools.IsVisible = true;
        DrawImageButton.Focus();
    }

    private async void CommitDraftInkClick(object? sender, RoutedEventArgs e) => await CommitDraftInkAsync();

    private async Task CommitDraftInkAsync()
    {
        if (_inkSaving || _inkLifetime is not { IsCancellationRequested: false } lifetime ||
            _commitInk is not { } commit || Viewer.Ink is not { HasStrokes: true, IsDrawing: false } ink ||
            Viewer.Source is not { } previous) return;
        _inkSaving = true;
        Viewer.InkInputEnabled = false;
        ImageInkPen.IsEnabled = ImageInkErase.IsEnabled = ImageInkDone.IsEnabled = ImageInkCancel.IsEnabled = false;
        DraftInkError.IsVisible = false;
        var token = lifetime.Token;
        try
        {
            var pixels = previous.PixelSize;
            var saved = await commit(pixels.Width, pixels.Height, ink.Snapshot(), token);
            if (token.IsCancellationRequested)
            {
                saved?.Dispose();
                return;
            }
            if (saved is null)
            {
                DraftInkError.IsVisible = true;
                return;
            }
            Viewer.ReplaceAnnotatedSource(saved);
            _savedInkBitmap?.Dispose();
            _savedInkBitmap = saved;
            LeaveDraftInk();
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        finally
        {
            _inkSaving = false;
            if (Viewer.Ink is { } current)
            {
                Viewer.InkInputEnabled = true;
                ImageInkPen.IsEnabled = ImageInkErase.IsEnabled = ImageInkCancel.IsEnabled = true;
                ImageInkDone.IsEnabled = current.HasStrokes;
                if (DraftInkError.IsVisible) ImageInkDone.Focus();
            }
            else
                ImageInkPen.IsEnabled = ImageInkErase.IsEnabled = ImageInkCancel.IsEnabled = true;
        }
    }

    private bool HandleDraftInkKey(KeyEventArgs e)
    {
        if (e.Key == Key.Enter && (Viewer.Ink is not null || _inkEnterHeld))
        {
            e.Handled = true; // A modified Enter or a held repeat must never click Done or reopen Draw.
            if (!_inkEnterHeld && e.KeyModifiers == KeyModifiers.None)
            {
                _inkEnterHeld = true;
                _ = CommitDraftInkAsync();
            }
            return true;
        }
        if (Viewer.Ink is null) return false;
        var primary = OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control;
        if (e.Key == Key.Z && e.KeyModifiers == primary)
        {
            e.Handled = true;
            if (!_inkSaving && Viewer.UndoInkStroke() && Viewer.Ink is { } remaining)
            {
                var restoreToolFocus = ImageInkDone.IsFocused && !remaining.HasStrokes;
                ImageInkDone.IsEnabled = remaining.HasStrokes;
                if (restoreToolFocus) (Viewer.EraseInk ? ImageInkErase : ImageInkPen).Focus();
            }
            return true;
        }
        if (e.Key == Key.Escape && e.KeyModifiers == KeyModifiers.None)
        {
            e.Handled = true;
            if (!_inkSaving) LeaveDraftInk();
        }
        return true;
    }
}
