using System.Xml;
using Avalonia.Media.Imaging;
using LiberCode.Contracts;
using LiberCode.Core.Preview;
using SkiaSharp;

namespace LiberCode.ViewModels;

internal static class NativeStaticSvgAttachmentPreview
{
    internal static Bitmap? Decode(MessageAttachment attachment, string snapshotRoot, int maxDimension)
    {
        return Render(StaticSvgAttachmentPreview.ReadOwnedSnapshot(attachment, snapshotRoot), maxDimension);
    }

    internal static Bitmap? Render(byte[]? bytes, int maxDimension)
    {
        if (bytes is null) return null;
        try
        {
            using var input = new MemoryStream(bytes, writable: false);
            using var thumbnail = ProjectFavicon.ReadVector(input, maxDimension);
            using var png = thumbnail?.Encode(SKEncodedImageFormat.Png, 100);
            if (png is null) return null;
            using var raster = png.AsStream();
            return new Bitmap(raster);
        }
        catch (Exception error) when (error is XmlException or InvalidOperationException or ArgumentException or
                                     FormatException or IOException or NotSupportedException)
        {
            return null;
        }
    }
}
