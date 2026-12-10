using LiberCode.Contracts;
using LiberCode.Core.Preview;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3NativeImageMimeBoundaryTests
{
    private const string OnePixelPng =
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+tmL8AAAAASUVORK5CYII=";
    private const string TinyPng =
        "iVBORw0KGgoAAAANSUhEUgAAAAIAAAADCAAAAACcgYFdAAAAGmVYSWZJSSoACAAAAAEAEgEDAAEAAAAGAAAAAAAAALdIESkAAAALSURBVHicY2CAAgAACQAB+1K4qQAAAABJRU5ErkJggg==";
    private const string OnePixelGif = "R0lGODlhAQABAIAAAAAAAP///yH5BAEAAAAALAAAAAABAAEAAAIBRAA7";

    [Theory]
    [InlineData(OnePixelGif, "image/gif", 0)]
    [InlineData(OnePixelPng, "image/png", 1)]
    [InlineData(TinyPng, "image/png", 2)]
    public void StandardBareBase64PaddingDoesNotChangeNativeContainerMime(string encoded, string mediaType, int padding)
    {
        Assert.Equal(padding, encoded.Length - encoded.TrimEnd('=').Length);
        // Native transport handles the base64 string separately from declared MIME;
        // its actual byte preflight does not parse a browser data URL.
        var bytes = Convert.FromBase64String(encoded);
        Assert.Equal(new LocalMediaPreviewResult(mediaType, LocalMediaPreviewError.None),
            LocalMediaPreviewPolicy.Inspect(bytes, mediaType));
        Assert.True(AttachmentImagePolicy.IsProviderRaster(mediaType));
        Assert.Equal(encoded, Convert.ToBase64String(bytes));
    }

    [Fact]
    public void NativeMimeDeclarationRemainsSeparateFromBrowserMimeParameters()
    {
        var bytes = Convert.FromBase64String(OnePixelPng);
        const string parametrized = "image/png;charset=utf-8";
        Assert.Equal(new LocalMediaPreviewResult("image/png", LocalMediaPreviewError.None),
            LocalMediaPreviewPolicy.Inspect(bytes));
        Assert.Equal(new LocalMediaPreviewResult(null, LocalMediaPreviewError.TypeMismatch),
            LocalMediaPreviewPolicy.Inspect(bytes, parametrized));
        Assert.False(AttachmentImagePolicy.IsProviderRaster(parametrized));
    }
}
