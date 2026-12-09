using LiberCode.Core.Orchestration;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3NativeMarkdownCjkLinkTests
{
    // Frozen T3 apps/mobile/src/lib/markdownDocument.test.ts:9.
    [Theory]
    [InlineData("参考链接：", "")]
    [InlineData("详见 ", "，这里有说明")]
    public void BareUrlConsumesNeitherAdjacentCjkProseNorFullwidthPunctuation(string before, string after)
    {
        const string href = "https://example.invalid/reference";
        var source = before + href + after;
        Assert.True(ChatWebUrls.TryReadBare(source, before.Length, out var end, out var destination));
        Assert.Equal(href, destination.AbsoluteUri);
        Assert.Equal(before, source[..before.Length]);
        Assert.Equal(after, source[end..]);
        Assert.Equal(source, ThreadFind.VisibleMarkdown(source));
    }
}
