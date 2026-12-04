using Avalonia.Media.Imaging;
using LiberCode.Core.Preview;

namespace LiberCode.ViewModels;

public sealed partial class MainWindowViewModel
{
    private static async Task<(Bitmap? Image, string Text)> LoadInspectorRasterAsync(string path, string[] imageRoots)
    {
        var snapshot = await LocalMediaPreviewSource.ReadAsync(path, imageRoots);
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

        // Signature checks alone do not prove that a raster is renderable. Never
        // fall back to treating a rejected image as text or expose decoder errors.
        try
        {
            using var content = new MemoryStream(bytes, writable: false);
            if (ComposerAttachment.DecodePreview(content, 1024) is { } image)
                return (image, "");
        }
        catch (Exception error) when (error is InvalidDataException or ArgumentException or
            InvalidOperationException or NotSupportedException) { }

        return (null, UiText.T("图像内容损坏或无法解码。"));
    }
}
