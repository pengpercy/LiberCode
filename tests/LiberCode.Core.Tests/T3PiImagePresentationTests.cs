using System.Text.Json;
using LiberCode.Providers;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3PiImagePresentationTests
{
    [Theory]
    [InlineData("89504E470D0A1A0A", "image/jpeg", "image/png")] // Pi adapter.test.ts:895.
    [InlineData("010203", "image/png", "image/png")] // Byte-preservation subset of :868.
    [InlineData("FFD8FF", "image/png", "image/jpeg")]
    [InlineData("474946383961", "image/png", "image/gif")]
    [InlineData("524946460000000057454250", "image/png", "image/webp")]
    [InlineData("89504E47", "image/jpeg", "image/jpeg")]
    public void WireLabelUsesTheRecognizedRasterSignatureAndPreservesBytes(string hex, string declared, string expected)
    {
        var bytes = Convert.FromHexString(hex);
        using var document = JsonDocument.Parse(ProviderSetup.PiImagePresentation(bytes, declared));
        var payload = document.RootElement;
        Assert.Equal("image", payload.GetProperty("type").GetString());
        Assert.Equal(expected, payload.GetProperty("mimeType").GetString());
        Assert.Equal(bytes, payload.GetProperty("data").GetBytesFromBase64());
    }
}
