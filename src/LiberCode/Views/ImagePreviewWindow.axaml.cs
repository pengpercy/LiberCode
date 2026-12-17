using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.Threading;
using LiberCode.Controls;
using LiberCode.Helpers;
using LiberCode.ViewModels;

namespace LiberCode.Views;

public partial class ImagePreviewWindow : Window
{
    private const double ZoomStepFactor = 1.25;

    private readonly Func<FileStream?> _openRaster;
    private readonly Func<string?> _getFullPath;
    private readonly string _suggestedName;
    private readonly bool _readOnly;
    private readonly double _naturalWidth;
    private readonly double _naturalHeight;
    private CancellationTokenSource? _toastCts;

    public ImagePreviewWindow() : this(null!, "", () => null, () => null) { }

    internal ImagePreviewWindow(
        Bitmap bitmap,
        string title,
        Func<FileStream?> openRaster,
        Func<string?> getFullPath,
        bool readOnly = false)
    {
        _readOnly = readOnly;
        _openRaster = openRaster;
        _getFullPath = getFullPath;
        _suggestedName = string.IsNullOrWhiteSpace(title) ? UiText.T("图片") : title;
        _naturalWidth = Math.Max(1, bitmap?.PixelSize.Width ?? 1);
        _naturalHeight = Math.Max(1, bitmap?.PixelSize.Height ?? 1);

        InitializeComponent();
        RequestedThemeVariant = ThemeVariant.Dark;
        MainWindow.ApplyDesktopChrome(this, titleBarHeight: 36);
        DesktopWindowChrome.AttachCaptionSpace(this, LeftCaptionSpace, RightCaptionSpace);

        Title = _suggestedName;
        TitleRun.Text = _suggestedName;
        DimensionsRun.Text = $"   {(int)_naturalWidth} × {(int)_naturalHeight}";
        Viewer.Source = bitmap;
        Viewer.ViewChanged += UpdateReadout;

        CopyImageButton.IsVisible = SaveImageButton.IsVisible = !readOnly;
        if (!readOnly) Viewer.ContextMenu = ChatImageInteraction.CreateContextMenu(
            Viewer,
            _openRaster,
            _getFullPath,
            () => _suggestedName,
            onPathCopied: () => ShowToast(UiText.T("已复制路径")),
            onImageSaved: () => ShowToast(UiText.T("已保存图片")),
            onImageCopied: () => ShowToast(UiText.T("已复制图片")));

        AddHandler(KeyDownEvent, HandleKeyDown, RoutingStrategies.Tunnel);
        AddHandler(KeyUpEvent, HandleKeyUp, RoutingStrategies.Tunnel);
        Deactivated += (_, _) => { Viewer.SetSpaceHeld(false); _inkEnterHeld = false; };
        Opened += (_, _) => Dispatcher.UIThread.Post(() =>
        {
            Viewer.FitToView();
            Viewer.Focus();
            UpdateReadout();
        }, DispatcherPriority.Loaded);
        Closed += (_, _) => _toastCts?.Cancel();
    }

    internal static async Task ShowAsync(
        Window owner,
        Bitmap bitmap,
        string title,
        Func<FileStream?> openRaster,
        Func<string?> getFullPath,
        bool readOnly = false,
        Func<int, int, DraftImageInk.Edits, CancellationToken, Task<Bitmap?>>? draftEdit = null)
    {
        var window = new ImagePreviewWindow(bitmap, title, openRaster, getFullPath, readOnly);
        window.ConfigureDraftInk(draftEdit);
        window.ApplyInitialWindowSize(owner);
        DesktopWindowPlacement.Prepare(window, DesktopWindowPlacement.Kind.ImagePreview, owner);
        await window.ShowDialog(owner);
    }

    private void ApplyInitialWindowSize(Window owner)
    {
        var maxWidth = Math.Clamp(owner.ClientSize.Width > 0 ? owner.ClientSize.Width * 0.88 : 1080, 660, 1180);
        var maxHeight = Math.Clamp(owner.ClientSize.Height > 0 ? owner.ClientSize.Height * 0.88 : 760, 480, 820);

        const double chromeX = 64;
        const double chromeY = 120;
        var availW = Math.Max(320, maxWidth - chromeX);
        var availH = Math.Max(240, maxHeight - chromeY);
        var fitScale = Math.Min(1.0, Math.Min(availW / _naturalWidth, availH / _naturalHeight));

        Width = Math.Clamp(Math.Round(_naturalWidth * fitScale + chromeX), 600, maxWidth);
        Height = Math.Clamp(Math.Round(_naturalHeight * fitScale + chromeY), 420, maxHeight);
    }

    private void TitleBarPointerPressed(object? sender, PointerPressedEventArgs args) =>
        MainWindow.MoveTitleBar(this, args);

    private void UpdateReadout()
    {
        ZoomLabel.Text = $"{Math.Round(Viewer.Zoom * 100)}%";
        HandButton.Classes.Set("on", Viewer.HandTool);
    }

    private void HandleKeyDown(object? sender, KeyEventArgs e)
    {
        if (HandleDraftInkKey(e)) return;
        if (HandleViewedGalleryKey(e)) return;
        var cmdOrCtrl = e.KeyModifiers.HasFlag(KeyModifiers.Meta) || e.KeyModifiers.HasFlag(KeyModifiers.Control);
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            Close();
            return;
        }
        if (e.Key == Key.Space)
        {
            e.Handled = true;
            Viewer.SetSpaceHeld(true);
            return;
        }
        if (e.Key == Key.H && !cmdOrCtrl)
        {
            e.Handled = true;
            ToggleHandTool();
            return;
        }
        if (cmdOrCtrl && e.Key == Key.C)
        {
            e.Handled = true;
            _ = TriggerCopyImageAsync();
            return;
        }
        if (cmdOrCtrl && e.Key == Key.S)
        {
            e.Handled = true;
            _ = TriggerSaveImageAsync();
            return;
        }
        if (e.Key is Key.OemPlus or Key.Add)
        {
            e.Handled = true;
            Viewer.ZoomBy(ZoomStepFactor);
            return;
        }
        if (e.Key is Key.OemMinus or Key.Subtract)
        {
            e.Handled = true;
            Viewer.ZoomBy(1.0 / ZoomStepFactor);
            return;
        }
        if (e.Key is Key.D0 or Key.NumPad0)
        {
            e.Handled = true;
            Viewer.FitToView();
            return;
        }
        if (e.Key is Key.D1 or Key.NumPad1)
        {
            e.Handled = true;
            Viewer.ActualSize();
            return;
        }
        if (e.Key == Key.R)
        {
            e.Handled = true;
            Viewer.Rotate(e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? 1 : -1);
        }
    }

    private void HandleKeyUp(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && _inkEnterHeld)
        {
            _inkEnterHeld = false;
            e.Handled = true;
            return;
        }
        if (e.Key == Key.Space && Viewer.Ink is null)
        {
            e.Handled = true;
            Viewer.SetSpaceHeld(false);
        }
    }

    private void ToggleHandTool()
    {
        Viewer.HandTool = !Viewer.HandTool;
        UpdateReadout();
    }

    private void OnHandToolClick(object? sender, RoutedEventArgs e) => ToggleHandTool();
    private void OnZoomOutClick(object? sender, RoutedEventArgs e) => Viewer.ZoomBy(1.0 / ZoomStepFactor);
    private void OnZoomInClick(object? sender, RoutedEventArgs e) => Viewer.ZoomBy(ZoomStepFactor);
    private void OnToggleFitActualClick(object? sender, RoutedEventArgs e) => Viewer.ToggleFitAndActual();
    private void OnRotateLeftClick(object? sender, RoutedEventArgs e) => Viewer.Rotate(-1);
    private void OnRotateRightClick(object? sender, RoutedEventArgs e) => Viewer.Rotate(1);
    private void OnCopyImageClick(object? sender, RoutedEventArgs e) => _ = TriggerCopyImageAsync();
    private void OnSaveImageClick(object? sender, RoutedEventArgs e) => _ = TriggerSaveImageAsync();

    private async Task TriggerCopyImageAsync()
    {
        if (_readOnly) return;
        if (await ChatImageInteraction.CopyImageAsync(this, _openRaster))
            ShowToast(UiText.T("已复制图片"));
    }

    private async Task TriggerSaveImageAsync()
    {
        if (_readOnly) return;
        if (await ChatImageInteraction.SaveImageAsync(this, _openRaster, _getFullPath, () => _suggestedName))
            ShowToast(UiText.T("已保存图片"));
    }

    private async void ShowToast(string message)
    {
        _toastCts?.Cancel();
        var cts = new CancellationTokenSource();
        _toastCts = cts;
        ToastLabel.Text = message;
        ToastBadge.IsVisible = true;
        try
        {
            await Task.Delay(1600, cts.Token);
            if (!cts.IsCancellationRequested)
                ToastBadge.IsVisible = false;
        }
        catch (TaskCanceledException)
        {
        }
    }
}
