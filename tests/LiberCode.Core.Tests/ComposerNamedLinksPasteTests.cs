using LiberCode.Core.Orchestration;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class ComposerNamedLinksPasteTests
{
    [Fact]
    public void KeepsRepeatedLabelsPointingToTheirOwnLiteralAddresses()
    {
        const string plain = "Guide: Guide, Guide.";
        const string html = "<p>Guide: <a href=\"https://example.com/start\">Guide</a>, <a href=\"https://example.com/end\">Guide</a>.</p>";
        Assert.Equal("Guide: [Guide](https://example.com/start), [Guide](https://example.com/end).",
            ComposerNamedLinksPaste.TryRestore(plain, html));
    }

    [Theory]
    [InlineData("Different label.", "<p><a href=\"https://example.com/start\">Guide</a>.</p>")]
    [InlineData("Guide", "<span><a href=\"https://example.com/start\">Guide</a></span>")]
    [InlineData("Guide", "<p><a href=\"/start\">Guide</a></p>")]
    [InlineData("Guide", "<p><a href=\"https://example.com/guide(part)\">Guide</a></p>")]
    [InlineData("https://example.com/start", "<p><a href=\"https://example.com/start\">https://example.com/start</a></p>")]
    [InlineData("Guide", "<p>Guide</p>")]
    public void LeavesOrdinaryPlainTextAuthoritativeOutsideTheExactLinkSlice(string plain, string html) =>
        Assert.Null(ComposerNamedLinksPaste.TryRestore(plain, html));
}
