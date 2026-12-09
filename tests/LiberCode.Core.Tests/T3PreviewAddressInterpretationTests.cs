using System.Net;
using LiberCode.Core.Preview;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3PreviewAddressInterpretationTests
{
    // Frozen packages/shared/src/preview.test.ts:46, :52, :139, :147.
    [Theory]
    [InlineData("localhost:3000/?next=https://example.com", "http://localhost:3000/?next=https://example.com")]
    [InlineData("//127.0.0.1:44605/health", "http://127.0.0.1:44605/health")]
    [InlineData("//example.com/docs", "https://example.com/docs")]
    [InlineData("localhost:5173", "http://localhost:5173/")]
    [InlineData("127.0.0.1:3000/path", "http://127.0.0.1:3000/path")]
    [InlineData("my-box.tailnet.ts.net", "https://my-box.tailnet.ts.net/")]
    [InlineData("cnn.com", "https://cnn.com/")]
    [InlineData("devbox:8080", "https://devbox:8080/")]
    [InlineData(" https://example.com/a b ", "https://example.com/a%20b")]
    [InlineData("example.com:8080", "https://example.com:8080/")]
    [InlineData("[::1]:3000", "http://[::1]:3000/")]
    [InlineData("app.localhost:5173", "http://app.localhost:5173/")]
    [InlineData("localhost./health", "http://localhost./health")]
    [InlineData("localhost.?debug=1", "http://localhost./?debug=1")]
    [InlineData("192.168.1.5:3000", "https://192.168.1.5:3000/")]
    [InlineData("127.0.0.2:3000/path", "http://127.0.0.2:3000/path")]
    [InlineData("127.0.0.2.example.com:3000", "https://127.0.0.2.example.com:3000/")]
    [InlineData("0.0.0.0?debug=1", "http://0.0.0.0/?debug=1")]
    public void InterpretsTheOuterAddressForDisplayOnly(string input, string expected)
    {
        Assert.Equal(new PreviewAddressResult(expected, PreviewAddressError.None), PreviewAddressPolicy.Interpret(input).Result);
    }

    [Theory]
    [InlineData("localhost:3000 is not responding")]
    [InlineData("weather")]
    [InlineData("//eslint-disable-next-line")]
    [InlineData("how to center a div")]
    [InlineData("what is cnn.com")]
    [InlineData("what is https://example.com")]
    [InlineData("what is 10:30")]
    [InlineData("note: buy milk")]
    [InlineData("https://user%40example.test/")]
    [InlineData("http://0x7f000001/")]
    [InlineData("//127.1/path")]
    [InlineData("//[::1%25lo]/")]
    [InlineData("https://example.test/line\nlink")]
    public void RejectsTextAndAmbiguitiesWithoutSearchOrNavigation(string text)
    {
        var rejected = PreviewAddressPolicy.Interpret(text);
        Assert.False(rejected.Result.IsAccepted);
        Assert.Null(rejected.Result.Address);
    }

    [Theory]
    [InlineData("about:blank", "about:")]
    [InlineData("mailto:alice@example.com", "mailto:")]
    [InlineData("javascript:alert(1)", "javascript:")]
    public void KnownNonwebSchemeIsReportedWithoutRetainingItsBody(string input, string protocol)
    {
        var result = PreviewAddressPolicy.Interpret(input);
        Assert.Equal(input.Length, result.InputLength);
        Assert.Equal(protocol, result.Protocol);
        Assert.Equal(PreviewAddressError.UnsupportedScheme, result.Result.Error);
        Assert.Null(result.Result.Address);
    }

    [Fact]
    public void DiagnosticAndStatusNeverRetainUrlSecrets()
    {
        const string input = "https://user:password@example.com:bad/path?access_token=secret#fragment";
        var result = PreviewAddressPolicy.Interpret(input);
        Assert.Equal(input.Length, result.InputLength);
        Assert.Equal("https:", result.Protocol);
        Assert.Equal(PreviewAddressError.Credentials, result.Result.Error);
        Assert.Null(result.Result.Address);
        foreach (var secret in new[] { "user", "password", "access_token", "secret", "fragment" })
            Assert.DoesNotContain(secret, result.ToString(), StringComparison.OrdinalIgnoreCase);
        Assert.Equal("https://example.com", PreviewAddressPolicy.RedactedDisplayLabel(
            "https://example.com/api/assets/signed-token/guide.pdf?access_token=secret#fragment"));
    }

    [Fact]
    public void DisplayOnlyResolutionAndRestoreNeverCreateAReadAddress()
    {
        var state = new PreviewAddressSession();
        state.BeginScope("", allowRestore: true);
        const string raw = "//127.0.0.1:3000/health path";
        state.Edit(raw);
        state.Validate();
        Assert.Equal("http://127.0.0.1:3000/health%20path", state.DisplayedAddress);
        Assert.Null(state.ValidatedReadAddress);
        state.Edit("bad text");
        state.Validate();
        Assert.True(state.TryRestore(state.Recovery));
        Assert.Equal(raw, state.Input);
        state.Validate();
        Assert.Null(state.ValidatedReadAddress);
        state.BeginScope("http://127.0.0.1:3000/health", allowRestore: true);
        Assert.Equal("http://127.0.0.1:3000/health", state.ValidatedReadAddress);
    }

    [Theory]
    [InlineData("http://0.0.0.0:3000/")]
    [InlineData("http://app.localhost:3000/")]
    [InlineData("http://127.0.0.2.example.com:3000/")]
    [InlineData("http://127.0.0.2:3000/")]
    public void DisplayClassificationsCannotBorrowAnExactDifferentTerminalListener(string address)
    {
        var owner = new PreviewTerminalOwner(1, 1);
        var proof = new LocalPreviewPort(owner, owner, "/fake/checkout", IPAddress.Loopback, 3000, 1);
        Assert.False(proof.Matches(new Uri(address)));
    }
}
