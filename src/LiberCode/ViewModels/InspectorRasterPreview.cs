using Avalonia.Media.Imaging;
using LiberCode.Core.Preview;

namespace LiberCode.ViewModels;

public sealed partial class MainWindowViewModel
{
    private static async Task<(Bitmap? Image, string Text)> LoadInspectorRasterAsync(string path, string[] imageRoots)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        var snapshot = await LocalMediaPreviewSource.ReadAsync(path, imageRoots, timeout.Token);
        if (snapshot.Bytes is not { } bytes)
        {
            return (null, UiText.T(snapshot.Error switch
            {
                LocalMediaPreviewError.Missing => "图像文件不存在，无法预览。",
                LocalMediaPreviewError.Empty => "图像文件为空，无法预览。",
                LocalMediaPreviewError.TooLarge => "图像超过 10 MB，无法预览。",
                LocalMediaPreviewError.Disallowed => "不允许预览此图像文件。",
                LocalMediaPreviewError.AccessDenied => "没有读取此图像的权限。",
                LocalMediaPreviewError.UnsupportedType or LocalMediaPreviewError.TypeMismatch =>
                    "不支持此图像格式，或图像内容与文件名不符。",
                _ => "无法读取图像预览。"
            }));
        }

        return DecodeInspectorRaster(bytes) is { } image
            ? (image, "") : (null, UiText.T("图像内容损坏或无法解码。"));
    }

    internal static Bitmap? DecodeInspectorRaster(byte[] bytes)
    {
        // The file and the web preview share a stricter decoded-pixel budget,
        // independently of the existing encoded-byte and visible-size budgets.
        try
        {
            using var content = new MemoryStream(bytes, writable: false);
            using (var wrapped = new SkiaSharp.SKManagedStream(content, false))
            using (var codec = SkiaSharp.SKCodec.Create(wrapped))
                if (codec is null || codec.Info.Width <= 0 || codec.Info.Height <= 0 ||
                    (long)codec.Info.Width * codec.Info.Height > 16_000_000) return null;
            content.Position = 0;
            return ComposerAttachment.DecodePreview(content, 1024);
        }
        catch (Exception error) when (error is InvalidDataException or ArgumentException or
            InvalidOperationException or NotSupportedException) { return null; }
    }
}
