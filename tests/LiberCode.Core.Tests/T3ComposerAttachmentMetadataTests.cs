using LiberCode.Contracts;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3ComposerAttachmentMetadataTests
{
    [Theory]
    [InlineData("photo.jpg", "image/jpeg", true)]
    [InlineData("export.dng.png", "image/png", true)]
    [InlineData("photo.webp", "image/webp", true)]
    [InlineData("photo.gif", "image/gif", true)]
    [InlineData("photo.heic", "", false)]
    [InlineData("scan.tif", "image/tiff", false)]
    [InlineData("photo.cr2", "image/x-canon-cr2", false)]
    [InlineData("layers.psd", "image/vnd.adobe.photoshop", false)]
    public void PersistedAttachmentKeepsOriginalDescriptorAndNativeRasterClassification(string name, string mime, bool isImage)
    {
        // Metadata-only declaration: an empty path can't refer to readable bytes.
        // The existing image bit distinguishes native provider-raster metadata
        // from everything else; it is not the T3 three-way paste classifier.
        var attachment = new MessageAttachment(name, mime, "");
        Assert.Equal((name, mime, ""), (attachment.Name, attachment.MimeType, attachment.FilePath));
        Assert.Equal(isImage, attachment.IsImage);
    }
}
