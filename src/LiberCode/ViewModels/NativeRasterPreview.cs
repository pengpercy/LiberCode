using System.Buffers;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using LiberCode.Core.Preview;
using SkiaSharp;

namespace LiberCode.ViewModels;

internal static class NativeRasterPreview
{
    internal static Bitmap Decode(Stream stream, int maxDimension, int maxPixels = 64_000_000) =>
        Decode(stream, maxDimension, out _, maxPixels);

    internal static Bitmap Decode(Stream stream, int maxDimension, out PixelSize naturalSize, int maxPixels = 64_000_000)
    {
        // Header metadata is bounded and advisory. The codec still verifies
        // dimensions and produces pixels, preserving the caller's trust boundary.
        var count = (int)Math.Min(stream.Length, RasterHeaderDimensions.MaximumHeaderBytes);
        var rented = ArrayPool<byte>.Shared.Rent(count);
        SKEncodedOrigin declaredOrigin;
        try
        {
            var header = rented.AsSpan(0, count);
            stream.Position = 0;
            stream.ReadExactly(header);
            if (!RasterHeaderDimensions.FitsPixelBudget(RasterHeaderDimensions.Read(header), maxPixels))
                throw new InvalidDataException("dimensions");
            declaredOrigin = (SKEncodedOrigin)RasterHeaderDimensions.ReadExifOrientation(header);
        }
        finally { ArrayPool<byte>.Shared.Return(rented, clearArray: true); }
        stream.Position = 0;

        int width;
        using (var wrapped = new SKManagedStream(stream, false))
        using (var codec = SKCodec.Create(wrapped) ?? throw new InvalidDataException("image"))
        {
            var info = codec.Info;
            if (info.Width <= 0 || info.Height <= 0 || (long)info.Width * info.Height > maxPixels)
                throw new InvalidDataException("dimensions");

            // Some native codecs omit PNG eXIf. Only use fallback metadata for
            // the two formats this reader knows, and never invert twice.
            var origin = codec.EncodedOrigin;
            if (origin == SKEncodedOrigin.TopLeft && codec.EncodedFormat is SKEncodedImageFormat.Png or SKEncodedImageFormat.Jpeg)
                origin = declaredOrigin;
            var swap = origin is >= SKEncodedOrigin.LeftTop and <= SKEncodedOrigin.LeftBottom;
            naturalSize = swap ? new PixelSize(info.Height, info.Width) : new PixelSize(info.Width, info.Height);
            if (origin is >= SKEncodedOrigin.TopRight and <= SKEncodedOrigin.LeftBottom)
                return DrawOriented(codec, origin, maxDimension);
            width = ScaleDimension(info.Width, info, maxDimension);
        }

        stream.Position = 0;
        return maxDimension == int.MaxValue ? new Bitmap(stream) : Bitmap.DecodeToWidth(stream, width);
    }

    private static Bitmap DrawOriented(SKCodec codec, SKEncodedOrigin orientation, int maxDimension)
    {
        var info = codec.Info;
        var scale = Math.Min(1f, maxDimension / (float)Math.Max(info.Width, info.Height));
        var decoded = codec.GetScaledDimensions(scale);
        var pixelInfo = new SKImageInfo(decoded.Width, decoded.Height, SKColorType.Bgra8888,
            info.AlphaType == SKAlphaType.Opaque ? SKAlphaType.Opaque : SKAlphaType.Premul);
        using var raw = new SKBitmap(pixelInfo);
        var rawPixels = raw.GetPixels();
        if (rawPixels == IntPtr.Zero || codec.GetPixels(pixelInfo, rawPixels) != SKCodecResult.Success)
            throw new InvalidDataException("image");

        var width = ScaleDimension(info.Width, info, maxDimension);
        var height = ScaleDimension(info.Height, info, maxDimension);
        var swap = orientation is >= SKEncodedOrigin.LeftTop and <= SKEncodedOrigin.LeftBottom;
        var size = new PixelSize(swap ? height : width, swap ? width : height);
        var bitmap = new WriteableBitmap(size, new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul);
        try
        {
            using var pixels = bitmap.Lock();
            using var surface = SKSurface.Create(
                new SKImageInfo(size.Width, size.Height, SKColorType.Bgra8888, SKAlphaType.Premul),
                pixels.Address, pixels.RowBytes) ?? throw new InvalidDataException("image");
            var canvas = surface.Canvas;
            canvas.Clear(SKColors.Transparent);
            canvas.SetMatrix(orientation switch
            {
                SKEncodedOrigin.TopRight => new SKMatrix(-1, 0, width, 0, 1, 0, 0, 0, 1),
                SKEncodedOrigin.BottomRight => new SKMatrix(-1, 0, width, 0, -1, height, 0, 0, 1),
                SKEncodedOrigin.BottomLeft => new SKMatrix(1, 0, 0, 0, -1, height, 0, 0, 1),
                SKEncodedOrigin.LeftTop => new SKMatrix(0, 1, 0, 1, 0, 0, 0, 0, 1),
                SKEncodedOrigin.RightTop => new SKMatrix(0, -1, height, 1, 0, 0, 0, 0, 1),
                SKEncodedOrigin.RightBottom => new SKMatrix(0, -1, height, -1, 0, width, 0, 0, 1),
                SKEncodedOrigin.LeftBottom => new SKMatrix(0, 1, 0, -1, 0, width, 0, 0, 1),
                _ => SKMatrix.Identity,
            });
            using var image = SKImage.FromBitmap(raw);
            canvas.DrawImage(image, new SKRect(0, 0, width, height), new SKSamplingOptions(SKFilterMode.Linear));
            canvas.Flush();
            return bitmap;
        }
        catch
        {
            bitmap.Dispose();
            throw;
        }
    }

    private static int ScaleDimension(int dimension, SKImageInfo info, int limit) =>
        Math.Max(1, (int)Math.Min(dimension, (long)limit * dimension / Math.Max(info.Width, info.Height)));
}
