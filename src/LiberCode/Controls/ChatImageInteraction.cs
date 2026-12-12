using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using LiberCode.ViewModels;
using LiberCode.Views;
using SkiaSharp;

namespace LiberCode.Controls;

internal static class ChatImageInteraction
{
    private static readonly Lazy<Cursor> LazyZoomInCursor = new(CreateZoomInCursor);
    private static readonly Lazy<Cursor> LazyGrabHandCursor = new(CreateGrabHandCursor);
    private static readonly Lazy<Cursor> LazyGrabbingHandCursor = new(CreateGrabbingHandCursor);

    internal static Cursor ZoomInCursor => LazyZoomInCursor.Value;
    internal static Cursor GrabHandCursor => LazyGrabHandCursor.Value;
    internal static Cursor GrabbingHandCursor => LazyGrabbingHandCursor.Value;

    internal static ContextMenu CreateContextMenu(
        Control anchor,
        Func<FileStream?> openRaster,
        Func<string?> getFullPath,
        Func<string> suggestedFileName,
        Action? onPathCopied = null,
        Action? onImageSaved = null,
        Action? onImageCopied = null)
    {
        var copyPath = new MenuItem { Header = UiText.T("复制完整路径") };
        copyPath.Click += async (_, args) =>
        {
            args.Handled = true;
            if (await CopyPathAsync(anchor, getFullPath))
                onPathCopied?.Invoke();
        };

        var save = new MenuItem { Header = UiText.T("保存图片") };
        save.Click += async (_, args) =>
        {
            args.Handled = true;
            if (await SaveImageAsync(anchor, openRaster, getFullPath, suggestedFileName))
                onImageSaved?.Invoke();
        };

        var copyImage = new MenuItem { Header = UiText.T("复制图片") };
        copyImage.Click += async (_, args) =>
        {
            args.Handled = true;
            if (await CopyImageAsync(anchor, openRaster))
                onImageCopied?.Invoke();
        };

        var menu = new ContextMenu
        {
            Items = { copyPath, save, copyImage }
        };
        menu.Opening += (_, _) =>
        {
            copyPath.IsEnabled = !string.IsNullOrWhiteSpace(getFullPath());
        };
        return menu;
    }

    internal static void Attach(
        Button button,
        Func<FileStream?> openRaster,
        Func<string?> getFullPath,
        Func<string> suggestedFileName)
    {
        button.Cursor = ZoomInCursor;
        button.ContextMenu = CreateContextMenu(button, openRaster, getFullPath, suggestedFileName);
    }

    internal static async Task PreviewImageAsync(
        Control anchor,
        Func<FileStream?> openRaster,
        Func<string?> getFullPath,
        string title)
    {
        if (TopLevel.GetTopLevel(anchor) is not Window owner) return;
        using var stream = openRaster();
        if (stream is null) return;
        try
        {
            using var bitmap = NativeRasterPreview.Decode(stream, int.MaxValue);
            await ImagePreviewWindow.ShowAsync(owner, bitmap, title, openRaster, getFullPath);
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException)
        {
        }
    }

    internal static async Task<bool> CopyPathAsync(Control anchor, Func<string?> getFullPath)
    {
        if (TopLevel.GetTopLevel(anchor)?.Clipboard is not { } clipboard) return false;
        var path = getFullPath();
        if (string.IsNullOrWhiteSpace(path)) return false;
        try
        {
            await clipboard.SetTextAsync(path);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException or System.Runtime.InteropServices.ExternalException)
        {
            return false;
        }
    }

    internal static async Task<bool> SaveImageAsync(
        Control anchor,
        Func<FileStream?> openRaster,
        Func<string?> getFullPath,
        Func<string> suggestedFileName)
    {
        if (TopLevel.GetTopLevel(anchor)?.StorageProvider is not { CanSave: true } storage) return false;

        var sourcePath = getFullPath();
        var fileName = !string.IsNullOrWhiteSpace(sourcePath)
            ? Path.GetFileName(sourcePath)
            : suggestedFileName();
        if (string.IsNullOrWhiteSpace(fileName)) fileName = "image.png";
        var extension = Path.GetExtension(fileName);
        if (string.IsNullOrWhiteSpace(extension))
        {
            extension = ".png";
            fileName += extension;
        }
        var defaultExt = extension.TrimStart('.');

        try
        {
            var destination = await storage.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = UiText.T("保存图片"),
                SuggestedFileName = fileName,
                DefaultExtension = defaultExt,
                FileTypeChoices =
                [
                    new FilePickerFileType(UiText.T("图片"))
                    {
                        Patterns = [$"*.{defaultExt}", "*.png", "*.jpg", "*.jpeg", "*.webp", "*.gif", "*.bmp"]
                    }
                ]
            });
            if (destination is null) return false;

            using var source = openRaster();
            if (source is null) return false;
            await using var output = await destination.OpenWriteAsync();
            output.SetLength(0);
            await source.CopyToAsync(output);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException or NotSupportedException)
        {
            return false;
        }
    }

    internal static async Task<bool> CopyImageAsync(Control anchor, Func<FileStream?> openRaster)
    {
        if (TopLevel.GetTopLevel(anchor)?.Clipboard is not { } clipboard) return false;
        try
        {
            using var stream = openRaster();
            if (stream is null) return false;
            using var bitmap = NativeRasterPreview.Decode(stream, int.MaxValue);
            await WritePngClipboardAsync(clipboard, bitmap);
            return true;
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException or System.Runtime.InteropServices.ExternalException)
        {
            return false;
        }
    }

    internal static async Task WritePngClipboardAsync(IClipboard clipboard, Bitmap bitmap)
    {
        // Clipboard implementations can resolve image data after this
        // call/source window ends. Flush is not a lifetime fence.
        using var encoded = new MemoryStream();
        bitmap.Save(encoded, PngBitmapEncoderOptions.Default);
        var snapshot = encoded.GetBuffer();
        var length = checked((int)encoded.Length);
        var item = DataTransferItem.Create(DataFormat.Bitmap, () =>
        {
            using var png = new MemoryStream(snapshot, 0, length, writable: false);
            return new Bitmap(png);
        });
        var transfer = new DataTransfer();
        transfer.Add(item);
        await clipboard.SetDataAsync(transfer);
        await clipboard.FlushAsync();
    }

    private static Cursor CreateZoomInCursor()
    {
        try
        {
            const int size = 24;
            using var surface = SKSurface.Create(new SKImageInfo(size, size, SKColorType.Rgba8888, SKAlphaType.Premul));
            if (surface is null) return new Cursor(StandardCursorType.Hand);
            var canvas = surface.Canvas;
            canvas.Clear(SKColors.Transparent);

            using var halo = new SKPaint
            {
                Color = new SKColor(255, 255, 255, 235),
                IsAntialias = true,
                Style = SKPaintStyle.Stroke,
                StrokeWidth = 3.4f,
                StrokeCap = SKStrokeCap.Round
            };
            using var stroke = new SKPaint
            {
                Color = new SKColor(24, 24, 28, 255),
                IsAntialias = true,
                Style = SKPaintStyle.Stroke,
                StrokeWidth = 1.7f,
                StrokeCap = SKStrokeCap.Round
            };
            using var fill = new SKPaint
            {
                Color = new SKColor(255, 255, 255, 210),
                IsAntialias = true,
                Style = SKPaintStyle.Fill
            };

            canvas.DrawLine(14.5f, 14.5f, 20.5f, 20.5f, halo);
            canvas.DrawCircle(9.5f, 9.5f, 6.5f, fill);
            canvas.DrawCircle(9.5f, 9.5f, 6.5f, halo);
            canvas.DrawLine(14.5f, 14.5f, 20.5f, 20.5f, stroke);
            canvas.DrawCircle(9.5f, 9.5f, 6.5f, stroke);

            canvas.DrawLine(6.8f, 9.5f, 12.2f, 9.5f, stroke);
            canvas.DrawLine(9.5f, 6.8f, 9.5f, 12.2f, stroke);

            using var snapshot = surface.Snapshot();
            using var encoded = snapshot.Encode(SKEncodedImageFormat.Png, 100);
            using var memory = new MemoryStream(encoded.ToArray());
            using var bitmap = new Bitmap(memory);
            return new Cursor(bitmap, new PixelPoint(10, 10));
        }
        catch (Exception)
        {
            return new Cursor(StandardCursorType.Hand);
        }
    }

    private static Cursor CreateGrabHandCursor() => CreateHandCursor(closed: false);
    private static Cursor CreateGrabbingHandCursor() => CreateHandCursor(closed: true);

    private static Cursor CreateHandCursor(bool closed)
    {
        try
        {
            const int size = 24;
            using var surface = SKSurface.Create(new SKImageInfo(size, size, SKColorType.Rgba8888, SKAlphaType.Premul));
            if (surface is null) return new Cursor(StandardCursorType.Hand);
            var canvas = surface.Canvas;
            canvas.Clear(SKColors.Transparent);

            using var path = new SKPath();
            if (!closed)
            {
                // Clean open-palm grab hand silhouette
                path.MoveTo(9.5f, 12.5f);
                path.LineTo(9.5f, 5.2f);
                path.ArcTo(new SKRect(9.5f, 4.0f, 11.7f, 6.2f), 180, 180, false);
                path.LineTo(11.7f, 10.2f);
                path.LineTo(11.7f, 4.2f);
                path.ArcTo(new SKRect(11.7f, 3.0f, 13.9f, 5.2f), 180, 180, false);
                path.LineTo(13.9f, 10.2f);
                path.LineTo(13.9f, 5.0f);
                path.ArcTo(new SKRect(13.9f, 3.8f, 16.1f, 6.0f), 180, 180, false);
                path.LineTo(16.1f, 10.8f);
                path.LineTo(16.1f, 7.2f);
                path.ArcTo(new SKRect(16.1f, 6.0f, 18.2f, 8.2f), 180, 180, false);
                path.LineTo(18.2f, 14.5f);
                path.QuadTo(18.2f, 19.5f, 13.4f, 19.8f);
                path.QuadTo(9.4f, 19.8f, 7.4f, 16.6f);
                path.LineTo(5.2f, 13.2f);
                path.ArcTo(new SKRect(4.8f, 11.3f, 7.2f, 13.5f), 205, 155, false);
                path.LineTo(9.5f, 14.2f);
                path.Close();
            }
            else
            {
                // Clean closed-fist grabbing hand silhouette
                path.MoveTo(8.5f, 12.0f);
                path.ArcTo(new SKRect(8.5f, 8.4f, 11.2f, 11.2f), 180, 180, false);
                path.ArcTo(new SKRect(11.0f, 8.0f, 13.8f, 10.8f), 180, 180, false);
                path.ArcTo(new SKRect(13.5f, 8.3f, 16.2f, 11.1f), 180, 180, false);
                path.ArcTo(new SKRect(15.8f, 9.2f, 18.3f, 11.8f), 180, 180, false);
                path.LineTo(18.3f, 14.6f);
                path.QuadTo(18.3f, 19.2f, 13.4f, 19.5f);
                path.QuadTo(9.2f, 19.5f, 7.3f, 16.2f);
                path.LineTo(5.9f, 13.5f);
                path.QuadTo(5.4f, 11.8f, 7.1f, 11.4f);
                path.LineTo(8.5f, 12.2f);
                path.Close();
            }

            using var fill = new SKPaint
            {
                Color = new SKColor(255, 255, 255, 245),
                IsAntialias = true,
                Style = SKPaintStyle.Fill
            };
            using var stroke = new SKPaint
            {
                Color = new SKColor(20, 20, 24, 255),
                IsAntialias = true,
                Style = SKPaintStyle.Stroke,
                StrokeWidth = 1.45f,
                StrokeJoin = SKStrokeJoin.Round,
                StrokeCap = SKStrokeCap.Round
            };

            canvas.DrawPath(path, fill);
            canvas.DrawPath(path, stroke);

            using var snapshot = surface.Snapshot();
            using var encoded = snapshot.Encode(SKEncodedImageFormat.Png, 100);
            using var memory = new MemoryStream(encoded.ToArray());
            using var bitmap = new Bitmap(memory);
            return new Cursor(bitmap, new PixelPoint(12, 12));
        }
        catch (Exception)
        {
            return new Cursor(StandardCursorType.Hand);
        }
    }
}
