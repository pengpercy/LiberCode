using LiberCode.Core.Orchestration;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3NativeMarkdownMediaRouteTests
{
    // Frozen T3 mobile markdownMedia.test.ts:57,72,106. Classification only:
    // none of these spellings can open, load, or authorize a file.
    [Theory]
    [InlineData("src/main.ts")]
    [InlineData("report.csv")]
    [InlineData("LICENSE")]
    public void FileDestinationsKeepTheSameLeafAcrossSupportedSpellings(string name)
    {
        foreach (var prefix in new[] { "", "./", "/fixture/work/", "file:///fixture/work/" })
        {
            var destination = Assert.IsType<MarkdownFilePosition>(MarkdownFileLinks.Parse(prefix + name));
            Assert.Equal(name.Split('/')[^1], MarkdownFileLinks.FileLinkLabel(destination));
            Assert.Null(destination.Line);
        }
    }

    [Fact]
    public void FilePositionAndSinglePercentDecodeStayDistinctFromWebRouting()
    {
        Assert.Equal(new MarkdownFilePosition("src/main.ts", 42), MarkdownFileLinks.Parse("src/main.ts:42"));
        Assert.Equal(new MarkdownFilePosition("/fixture/work/report#one%20.pdf"),
            MarkdownFileLinks.Parse("/fixture/work/report%23one%2520.pdf"));
        Assert.Null(MarkdownFileLinks.Parse("https://example.invalid/report%23one%2520.pdf"));
        Assert.False(ChatWebUrls.TryCreate("javascript:report.csv", out _));
        Assert.Null(MarkdownFileLinks.Parse("javascript:report.csv"));
    }
}
