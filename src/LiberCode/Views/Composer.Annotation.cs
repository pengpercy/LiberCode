using System.Security.Cryptography;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using LiberCode.Controls;
using LiberCode.Core.Preview;
using LiberCode.ViewModels;
using SkiaSharp;

namespace LiberCode.Views;

public partial class Composer
{
    private async Task OpenDraftRasterPreviewAsync(Window owner, MainWindowViewModel workspace,
        ComposerAttachment original, Bitmap bitmap, Stream exactOpenedStream)
    {
        var shown = original;
        MainWindowViewModel.DraftPngTarget? target = null;
        var pixels = bitmap.PixelSize;
        if (pixels.Width is > 0 and <= DraftImageInk.MaximumAxis && pixels.Height is > 0 and <= DraftImageInk.MaximumAxis &&
            (long)pixels.Width * pixels.Height <= DraftImageInk.MaximumPixels && original.MimeType == "image/png" && HasUprightPng(exactOpenedStream))
            target = workspace.CaptureDraftPng(original);

        await ImagePreviewWindow.ShowAsync(owner, bitmap, original.Name,
            () => shown.TryOpenImageStream(out var stream) ? stream : null, () => shown.LocalPath,
            draftEdit: target is null ? null : SaveDraftInk);

        async Task<Bitmap?> SaveDraftInk(int width, int height, DraftImageInk.Edits edits, CancellationToken token)
        {
            if (target is not { } captured || !OwnsPreview(captured)) return null;
            Bitmap? preview = null;
            try
            {
                var bytes = await Task.Run(() => EncodeDraftInkAsync(captured.Original, width, height, edits, token), token);
                token.ThrowIfCancellationRequested();
                if (bytes is null || !OwnsPreview(captured)) return null;
                // Prepare the display before committing; a decode failure cannot
                // make a successfully-written draft look like a failed save.
                using (var flattened = new MemoryStream(bytes, writable: false))
                    preview = NativeRasterPreview.Decode(flattened, int.MaxValue, DraftImageInk.MaximumPixels);
                if (await workspace.SaveDraftPngAsync(captured, bytes, token) is not { } saved) return null;
                shown = saved;
                target = workspace.CaptureDraftPng(saved);
                var transferred = preview;
                preview = null;
                return transferred;
            }
            catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or
                InvalidOperationException or NotSupportedException)
            {
                return null;
            }
            finally { preview?.Dispose(); }
        }

        bool OwnsPreview(MainWindowViewModel.DraftPngTarget captured) =>
            ReferenceEquals(DataContext, workspace) && ReferenceEquals(TopLevel.GetTopLevel(this), owner) &&
            owner.IsVisible && workspace.OwnsDraftPng(captured);
    }

    private static bool HasUprightPng(Stream stream)
    {
        var count = (int)Math.Min(stream.Length, RasterHeaderDimensions.MaximumHeaderBytes);
        var header = new byte[count];
        stream.Position = 0;
        stream.ReadExactly(header);
        return RasterHeaderDimensions.ReadExifOrientation(header) == (int)SKEncodedOrigin.TopLeft;
    }

    private static async Task<byte[]?> EncodeDraftInkAsync(ComposerAttachment source, int width, int height,
        DraftImageInk.Edits edits, CancellationToken token)
    {
        if (source.QueueSnapshot is not { MimeType: "image/png", SizeBytes: > 0 and <= ComposerAttachment.MaxImageBytes } exact ||
            !source.TryOpenImageStream(out var stream)) return null;
        byte[] input;
        using (stream)
        {
            if (stream.Length != exact.SizeBytes) return null;
            input = new byte[(int)exact.SizeBytes];
            await stream.ReadExactlyAsync(input, token);
        }
        token.ThrowIfCancellationRequested();
        if (Convert.ToHexString(SHA256.HashData(input)) != exact.Hash ||
            RasterHeaderDimensions.ReadExifOrientation(input.AsSpan(0,
                Math.Min(input.Length, RasterHeaderDimensions.MaximumHeaderBytes))) != (int)SKEncodedOrigin.TopLeft)
            return null;
        return DraftImageInk.Encode(input, width, height, edits);
    }
}
