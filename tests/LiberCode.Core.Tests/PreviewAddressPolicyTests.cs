using LiberCode.Core.Preview;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class PreviewAddressPolicyTests
{
    [Theory]
    [InlineData(" localhost:5173/page?x=1#main ", "http://localhost:5173/page?x=1#main")]
    [InlineData("app.localhost:5173/page", "http://app.localhost:5173/page")]
    [InlineData("127.0.0.42:3000/path", "http://127.0.0.42:3000/path")]
    [InlineData("[::1]:4173/", "http://[::1]:4173/")]
    [InlineData("HTTPS://example.test:443/path?q=one%20two", "https://example.test/path?q=one%20two")]
    [InlineData("file:///tmp/Selected%20image.png", "file:///tmp/Selected%20image.png")]
    public void NormalizesLocalShorthandAndExistingExplicitAddressLabels(string input, string expected)
    {
        var result = PreviewAddressPolicy.Normalize(input);
        Assert.True(result.IsAccepted);
        Assert.Equal(expected, result.Address);
    }

    [Theory]
    [InlineData("", PreviewAddressError.Empty)]
    [InlineData("http://", PreviewAddressError.Malformed)]
    [InlineData("http://localhost:99999", PreviewAddressError.Malformed)]
    [InlineData("http://localhost:0", PreviewAddressError.Malformed)]
    [InlineData("http://localhost:8080/path here", PreviewAddressError.Malformed)]
    [InlineData("http://localhost:8080/has\nnewline", PreviewAddressError.Malformed)]
    [InlineData("ftp://localhost/index.html", PreviewAddressError.UnsupportedScheme)]
    [InlineData("example.test:3000", PreviewAddressError.UnsupportedScheme)]
    [InlineData("//example.test/path", PreviewAddressError.Malformed)]
    [InlineData("https://name:password@example.test/", PreviewAddressError.Credentials)]
    [InlineData("https://@example.test/", PreviewAddressError.Credentials)]
    [InlineData("file://files.example.test/share/picture.png", PreviewAddressError.NetworkFile)]
    public void RejectsASurfaceWithoutEchoingInvalidInput(string input, PreviewAddressError expected)
    {
        var result = PreviewAddressPolicy.Normalize(input);
        Assert.False(result.IsAccepted);
        Assert.Equal(expected, result.Error);
        Assert.Null(result.Address);
    }
}
