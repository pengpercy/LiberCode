using System.Reflection;
using LiberCode.ViewModels;
using SkiaSharp;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void T3AttachmentPreviewSizing()
    {
        // Only the in-memory sizing decision, not the codec, image files,
        // composer import, provider payload, or the desktop preview window.
        var rasterPreview = typeof(ComposerAttachment).Assembly.GetType("LiberCode.ViewModels.NativeRasterPreview", throwOnError: true)!;
        var dimension = rasterPreview.GetMethod("ScaleDimension", BindingFlags.Static | BindingFlags.NonPublic)!;

        Fit(4000, 2000, 2000, 2000, 1000); // Exact frozen T3 arithmetic input.
        Fit(2000, 4000, 2000, 1000, 2000);
        Fit(4000, 2000, 128, 128, 64); // Existing composer thumbnail bound.
        Fit(4000, 2000, 960, 960, 480); // Existing opened composer preview bound.
        Fit(799, 611, 960, 799, 611); // Native preview does not upscale.
        Fit(1, 4000, 128, 1, 128); // Native smallest nonempty dimension.

        void Fit(int width, int height, int cap, int targetWidth, int targetHeight)
        {
            var metadata = new SKImageInfo(width, height);
            Require(Scale(width) == targetWidth && Scale(height) == targetHeight,
                $"native bounded preview fits synthetic {width}×{height} into {cap} without touching the original");
            int Scale(int side) => (int)dimension.Invoke(null, [side, metadata, cap])!;
        }
    }
}
