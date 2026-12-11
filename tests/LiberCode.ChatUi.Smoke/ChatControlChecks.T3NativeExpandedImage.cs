using System.Reflection;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Input.Raw;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using LiberCode.Controls;
using LiberCode.Views;
using SkiaSharp;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void T3NativeExpandedImage()
    {
        using var pixels = new WriteableBitmap(new PixelSize(960, 600), new Vector(96, 96),
            PixelFormat.Bgra8888, AlphaFormat.Opaque);
        using (var frame = pixels.Lock())
        {
            var stripe = new byte[960 * 4];
            for (var x = 0; x < 960; x++)
            {
                stripe[x * 4] = (byte)(x % 255);
                stripe[x * 4 + 1] = 64;
                stripe[x * 4 + 2] = 128;
                stripe[x * 4 + 3] = 255;
            }
            for (var y = 0; y < 600; y++)
                Marshal.Copy(stripe, 0, IntPtr.Add(frame.Address, y * frame.RowBytes), stripe.Length);
        }

        var constructor = typeof(ImagePreviewWindow).GetConstructors(BindingFlags.Instance | BindingFlags.NonPublic).Single();
        var sourceCalls = 0;
        Func<FileStream?> open = () => { sourceCalls++; throw new InvalidOperationException("Unexpected source open."); };
        Func<string?> path = () => { sourceCalls++; throw new InvalidOperationException("Unexpected path request."); };
        var window = (ImagePreviewWindow)constructor.Invoke([pixels, "Synthetic image", open, path, true]);
        window.Width = 660;
        window.Height = 480;
        window.Show();
        try
        {
            Pump(180);
            var canvas = window.FindControl<ZoomImageCanvas>("Viewer")!;
            var zoomIn = window.FindControl<Button>("ZoomInButton")!;
            var fitButton = window.FindControl<Button>("ZoomReadoutButton")!;
            var readout = window.FindControl<TextBlock>("ZoomLabel")!;
            var fit = canvas.Zoom;
            Require(ReferenceEquals(canvas.Source, pixels) && canvas.IsFit && fit is > 0 and < 1 &&
                canvas.Bounds.Width > 0 && canvas.Bounds.Height > 0,
                "the actual read-only image viewer lays out and fits only the supplied memory pixels");
            Require(!window.FindControl<Button>("SaveImageButton")!.IsEffectivelyVisible &&
                !window.FindControl<Button>("CopyImageButton")!.IsEffectivelyVisible && canvas.ContextMenu is null,
                "the read-only viewer exposes neither image writes nor clipboard actions");

            Click(window, zoomIn, 115);
            Require(!canvas.IsFit && canvas.Zoom > fit && readout.Text == $"{Math.Round(canvas.Zoom * 100)}%",
                "the actual toolbar zooms the view and updates its readout");
            Click(window, fitButton, 115);
            Require(canvas.IsFit && Math.Abs(canvas.Zoom - fit) < 0.01 && ReferenceEquals(canvas.Source, pixels),
                "return to fit restores view state without reloading or changing the image");

            window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            Pump(130);
            Require(!window.IsVisible && sourceCalls == 0 && pixels.PixelSize == new PixelSize(960, 600),
                "Escape closes the actual native viewer without opening any image source");
        }
        finally { if (window.IsVisible) window.Close(); }

        NativeImageClipboardSnapshot(constructor);
    }

    private static void NativeImageClipboardSnapshot(ConstructorInfo previewConstructor)
    {
        var root = Directory.CreateTempSubdirectory("libercode-native-image-clipboard-");
        try
        {
            var source = Path.Combine(root.FullName, "fixture.png");
            using (var original = new SKBitmap(3, 2))
            {
                original.Erase(SKColors.MediumPurple);
                original.SetPixel(1, 1, SKColors.Orange);
                using var png = original.Encode(SKEncodedImageFormat.Png, 100);
                File.WriteAllBytes(source, png.ToArray());
            }

            using var pixels = new Bitmap(source);
            Func<FileStream?> open = () => File.OpenRead(source);
            Func<string?> path = () => source;
            var preview = (ImagePreviewWindow)previewConstructor.Invoke([pixels, "Clipboard fixture", open, path, false]);
            var receiving = new Window { Width = 380, Height = 240, Content = new Button { Content = "Paste target" } };
            preview.Show();
            try
            {
                Pump(100);
                Click(preview, preview.FindControl<Button>("CopyImageButton")!);
                receiving.Show();
                receiving.Activate();
                preview.Close();
                File.Delete(source);
                Pump(100);

                var clipboard = receiving.Clipboard!;
                // Deferred consumers own their readbacks independently. Closing
                // the viewer or disposing the first read must not break the next.
                VerifyReadback();
                VerifyReadback();

                void VerifyReadback()
                {
                    try
                    {
                        var read = clipboard.TryGetBitmapAsync();
                        for (var i = 0; i < 80 && !read.IsCompleted; i++) Pump(20);
                        Require(read.IsCompleted, "native clipboard resolves its image format");
                        using var bitmap = read.GetAwaiter().GetResult();
                        Require(bitmap is not null, "the image viewer writes a native clipboard bitmap format");
                        using var bytes = new MemoryStream();
                        bitmap!.Save(bytes, PngBitmapEncoderOptions.Default);
                        using var decoded = SKBitmap.Decode(bytes.ToArray());
                        Require(decoded is { Width: 3, Height: 2 } && decoded.GetPixel(0, 0) == SKColors.MediumPurple &&
                            decoded.GetPixel(1, 1) == SKColors.Orange,
                            "deferred clipboard reads preserve the copied PNG pixels in another window");
                    }
                    catch (ObjectDisposedException error)
                    {
                        throw new InvalidOperationException("The native clipboard bitmap remains readable after the source window closes.", error);
                    }
                }
            }
            finally
            {
                if (preview.IsVisible) preview.Close();
                if (receiving.IsVisible) receiving.Close();
            }
        }
        finally { root.Delete(recursive: true); }
    }
}
