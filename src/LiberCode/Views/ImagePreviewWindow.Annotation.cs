using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using LiberCode.Controls;
using LiberCode.ViewModels;

namespace LiberCode.Views;

public partial class ImagePreviewWindow
{
    private Func<int, int, DraftImageInk.Edits, CancellationToken, Task<Bitmap?>>? _commitInk;
    private CancellationTokenSource? _inkLifetime;
    private ContextMenu? _nonEditingMenu;
    private Bitmap? _savedInkBitmap;
    private bool _inkSaving, _inkEnterHeld;
    private Point? _labelAnchor;
    private double _labelSize;
    private int _labelColor;
    private static readonly Color[] LabelColors =
        [Color.FromRgb(37, 99, 235), Color.FromRgb(239, 68, 68), Color.FromRgb(245, 158, 11),
         Color.FromRgb(34, 197, 94), Colors.White, Colors.Black];

    private Button[] Swatches => [ImageInkTheme, ImageInkRed, ImageInkOrange, ImageInkGreen, ImageInkWhite, ImageInkBlack];

    internal void ConfigureDraftInk(Func<int, int, DraftImageInk.Edits, CancellationToken, Task<Bitmap?>>? commit)
    {
        if (_readOnly || commit is null || Viewer.Source?.PixelSize is not { Width: > 0 and <= DraftImageInk.MaximumAxis,
            Height: > 0 and <= DraftImageInk.MaximumAxis } pixels ||
            (long)pixels.Width * pixels.Height > DraftImageInk.MaximumPixels) return;
        _commitInk = commit;
        DrawImageButton.IsVisible = true;
        Viewer.InkGestureFinished += FinishInkGesture;
        Viewer.InkLabelRequested += BeginLabel;
        foreach (var swatch in Swatches)
            swatch.AddHandler(PointerPressedEvent, SwatchPointerPressed, RoutingStrategies.Tunnel);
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
        _labelColor = 0;
        SetDraftInkTool(false);
        ImageInkPen.Focus();
    }

    private void ChooseDraftInkPen(object? sender, RoutedEventArgs e) => SetDraftInkTool(false);
    private void ChooseDraftInkEraser(object? sender, RoutedEventArgs e) => SetDraftInkTool(true);

    private void ChooseDraftInkText(object? sender, RoutedEventArgs e) => SetDraftInkTool(false, label: true);

    private void SetDraftInkTool(bool erase, bool label = false)
    {
        if (_inkSaving || Viewer.Ink is null) return;
        FinishLabel(keep: true);
        Viewer.EraseInk = erase;
        Viewer.LabelInk = label;
        ImageInkPen.Classes.Set("on", !erase && !label);
        ImageInkErase.Classes.Set("on", erase);
        ImageInkText.Classes.Set("on", label);
        ImageInkColors.IsVisible = label;
        UpdateSwatches();
        ImageInkDone.IsEnabled = Viewer.Ink.HasMarks;
    }

    private void BeginLabel(Point anchor)
    {
        if (_inkSaving || Viewer.Ink is not { } ink) return;
        FinishLabel(keep: true);
        if (!ink.CanStartLabel) return;
        _labelAnchor = anchor;
        _labelSize = Math.Clamp(20 / Viewer.Zoom, 12, 64);
        ImageInkTextInput.IsVisible = true;
        ImageInkTextInput.Focus();
    }

    private void DraftInkTextChanged(object? sender, TextChangedEventArgs e) => UpdateLabel();

    private void UpdateLabel()
    {
        if (_inkSaving || _labelAnchor is not { } anchor || Viewer.Ink is not { } ink ||
            Viewer.Source is not { } source) return;
        var outline = _labelColor is 0 or 5 ? Color.FromArgb(217, 255, 255, 255) : Color.FromArgb(153, 0, 0, 0);
        ink.UpdateLabel(anchor, ImageInkTextInput.Text ?? "", LabelColors[_labelColor], outline, _labelSize, source.PixelSize);
        Viewer.InvalidateVisual();
        ImageInkDone.IsEnabled = ink.HasMarks;
    }

    private void FinishLabel(bool keep)
    {
        if (_labelAnchor is null) return;
        if (keep) UpdateLabel();
        _labelAnchor = null;
        Viewer.Ink?.FinishLabel(keep);
        ImageInkTextInput.IsVisible = false;
        ImageInkTextInput.Text = "";
        Viewer.InvalidateVisual();
        ImageInkDone.IsEnabled = Viewer.Ink?.HasMarks == true;
    }

    private void SwatchPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        // Intercept mouse activation before the button can steal the native TextBox/IME session.
        if (!ImageInkTextInput.IsKeyboardFocusWithin || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        e.Handled = true;
        ChooseDraftLabelColor(sender, e);
    }

    private void ChooseDraftLabelColor(object? sender, RoutedEventArgs e)
    {
        if (_inkSaving || !Viewer.LabelInk || sender is not Button button) return;
        var index = Array.IndexOf(Swatches, button);
        if (index < 0) return;
        _labelColor = index;
        UpdateSwatches();
        UpdateLabel();
        if (_labelAnchor is not null && !ImageInkTextInput.IsKeyboardFocusWithin)
            ImageInkTextInput.Focus();
    }

    private void UpdateSwatches()
    {
        var swatches = Swatches;
        for (var i = 0; i < swatches.Length; i++)
            swatches[i].Classes.Set("on", i == _labelColor);
    }

    private void FinishInkGesture()
    {
        if (Viewer.Ink is null || _inkSaving) return;
        ImageInkDone.IsEnabled = Viewer.Ink.HasMarks;
        if (ImageInkDone.IsEnabled) ImageInkDone.Focus();
        else if (Viewer.EraseInk) ImageInkErase.Focus();
    }

    private void CancelDraftInk(object? sender, RoutedEventArgs e)
    {
        if (!_inkSaving) LeaveDraftInk();
    }

    private void LeaveDraftInk()
    {
        FinishLabel(keep: false);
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
            _commitInk is not { } commit || Viewer.Ink is not { HasMarks: true, IsDrawing: false } ink ||
            Viewer.Source is not { } previous) return;
        UpdateLabel();
        if (!ink.HasMarks) return;
        _inkSaving = true;
        ImageInkTextInput.IsEnabled = ImageInkText.IsEnabled = ImageInkColors.IsEnabled = false;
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
            ImageInkTextInput.IsEnabled = ImageInkText.IsEnabled = ImageInkColors.IsEnabled = true;
            if (Viewer.Ink is { } current)
            {
                Viewer.InkInputEnabled = true;
                ImageInkPen.IsEnabled = ImageInkErase.IsEnabled = ImageInkCancel.IsEnabled = true;
                ImageInkDone.IsEnabled = current.HasMarks;
                if (DraftInkError.IsVisible) ImageInkDone.Focus();
            }
            else
                ImageInkPen.IsEnabled = ImageInkErase.IsEnabled = ImageInkCancel.IsEnabled = true;
        }
    }

    private bool HandleDraftInkKey(KeyEventArgs e)
    {
        if (Viewer.Ink is not null && ImageInkTextInput.IsKeyboardFocusWithin)
        {
            // A preview-window tunnel handler runs before native TextBox/IME key handlers.
            if (e.Key is Key.ImeProcessed or Key.DeadCharProcessed ||
                ImageInkTextInput.GetVisualDescendants().OfType<TextPresenter>().Any(p => p.PreeditText is { Length: > 0 }))
                return true;
            if (e.KeyModifiers == KeyModifiers.None && e.Key is (Key.Enter or Key.Escape))
            {
                e.Handled = true;
                if (e.Key == Key.Enter) _inkEnterHeld = true;
                FinishLabel(keep: e.Key == Key.Enter);
                if (ImageInkDone.IsEnabled) ImageInkDone.Focus();
                else ImageInkText.Focus();
            }
            return true;
        }
        if (!_inkSaving && Viewer.Ink is not null && e.Key == Key.T && e.KeyModifiers == KeyModifiers.None)
        {
            SetDraftInkTool(false, label: true);
            ImageInkText.Focus();
            e.Handled = true;
            return true;
        }
        if (e.Key == Key.Enter && (ImageInkText.IsFocused || Swatches.Any(button => button.IsFocused)) &&
            !_inkEnterHeld && e.KeyModifiers == KeyModifiers.None)
            return true; // Let the focused label tool or swatch activate instead of invoking Done.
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
                var restoreToolFocus = ImageInkDone.IsFocused && !remaining.HasMarks;
                ImageInkDone.IsEnabled = remaining.HasMarks;
                if (restoreToolFocus) (Viewer.LabelInk ? ImageInkText : Viewer.EraseInk ? ImageInkErase : ImageInkPen).Focus();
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
