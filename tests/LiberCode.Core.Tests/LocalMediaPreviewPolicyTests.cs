using LiberCode.Core.Preview;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class LocalMediaPreviewPolicyTests
{
    [Theory]
    [InlineData("89504E470D0A1A0A0000000D49484452000000010000000108060000001F15C489", "image/png")]
    [InlineData("FFD8FFE000044A46FFD9", "image/jpeg")]
    [InlineData("474946383961010001000000003B", "image/gif")]
    [InlineData("524946460E000000574542505650384C010000002F00", "image/webp")]
    public void RecognizesAllowlistedStructuresWithoutDecoding(string hex, string mediaType)
    {
        var snapshot = Convert.FromHexString(hex);
        Assert.Equal(new LocalMediaPreviewResult(mediaType, LocalMediaPreviewError.None), LocalMediaPreviewPolicy.Inspect(snapshot));
        Assert.Equal(new LocalMediaPreviewResult(mediaType, LocalMediaPreviewError.None),
            LocalMediaPreviewPolicy.Inspect(snapshot, mediaType.ToUpperInvariant()));
        Assert.Equal(LocalMediaPreviewError.TypeMismatch, LocalMediaPreviewPolicy.Inspect(snapshot, "text/html").Error);
        Assert.Equal(LocalMediaPreviewError.TypeMismatch, LocalMediaPreviewPolicy.Inspect(snapshot, mediaType + "; charset=utf-8").Error);
    }

    [Theory]
    [InlineData("<svg xmlns='http://www.w3.org/2000/svg'>", "image/svg+xml")]
    [InlineData("<html><img src='https://example.invalid/a.png'>", "image/png")]
    [InlineData("https://example.invalid/image.jpg", "image/jpeg")]
    [InlineData("file:///tmp/window.gif", "image/gif")]
    [InlineData("data:image/webp;base64,UklGRg", "image/webp")]
    [InlineData("GIF89a<html>", "image/gif")]
    [InlineData("RIFF0000WEBP", "image/webp")]
    public void RejectsLabelsMarkupAndTruncatedHeaders(string value, string declared)
    {
        var result = LocalMediaPreviewPolicy.Inspect(System.Text.Encoding.UTF8.GetBytes(value), declared);
        Assert.Equal(new LocalMediaPreviewResult(null, LocalMediaPreviewError.UnsupportedType), result);
    }

    [Fact]
    public void BoundsSnapshotBeforeIdentifyingItsType()
    {
        Assert.Equal(LocalMediaPreviewError.Empty, LocalMediaPreviewPolicy.Inspect(ReadOnlySpan<byte>.Empty).Error);
        var snapshot = new byte[LocalMediaPreviewPolicy.MaxBytes + 1];
        Convert.FromHexString("89504E470D0A1A0A0000000D49484452000000010000000108060000001F15C489").CopyTo(snapshot, 0);
        Assert.Equal("image/png", LocalMediaPreviewPolicy.Inspect(snapshot.AsSpan(0, LocalMediaPreviewPolicy.MaxBytes)).MediaType);
        Assert.Equal(LocalMediaPreviewError.TooLarge, LocalMediaPreviewPolicy.Inspect(snapshot).Error);
    }
}
