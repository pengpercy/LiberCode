using LiberCode.Core.Orchestration;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class ChatWebUrlsTests
{
    [Theory]
    [InlineData("See https://example.invalid/a(b)?q=1.", "https://example.invalid/a(b)?q=1")]
    [InlineData("See (http://localhost:8080/x).", "http://localhost:8080/x")]
    [InlineData("See http://[::1]:8080/x]", "http://[::1]:8080/x")]
    [InlineData("中文 https://example.invalid/help。", "https://example.invalid/help")]
    [InlineData("文档：https://example.invalid/help。", "https://example.invalid/help")]
    [InlineData("看「https://example.invalid/help」", "https://example.invalid/help")]
    public void SeparatesVisiblePunctuationFromTheDestination(string phrase, string link)
    {
        var start = phrase.IndexOf("http", StringComparison.Ordinal);
        Assert.True(ChatWebUrls.TryReadBare(phrase, start, out var end, out _));
        Assert.Equal(link, phrase[start..end]);
    }

    [Theory]
    [InlineData("javascript:alert(1)")]
    [InlineData("file:///tmp/example")]
    [InlineData("custom://example.invalid")]
    [InlineData("https://")]
    [InlineData("https://example.invalid/a b")]
    [InlineData("http://example.invalid\\danger")]
    [InlineData("https://example.invalid/\r\nhead")]
    public void OnlyUnambiguousHttpOrHttpsRoutesAreBrowserCandidates(string text) =>
        Assert.False(ChatWebUrls.TryCreate(text, out _));

    [Fact]
    public void RawTagsRemainInertAndAParentSchemeDoesNotBecomeAnotherLink()
    {
        const string source = "<a href=\"https://example.invalid\">";
        Assert.Equal(source.Length, ChatWebUrls.EndOfInertTag(source, 0));
        Assert.Equal(0, ChatWebUrls.EndOfInertTag("<https://example.invalid>", 0));
        Assert.False(ChatWebUrls.TryReadBare("custom://https://example.invalid", 9, out _, out _));
    }
    [Fact]
    public void AnOverlongBareUrlCannotBecomeALinkToItsTruncatedPrefix() =>
        Assert.False(ChatWebUrls.TryReadBare("https://example.invalid/" + new string('x', 12000), 0, out _, out _));
}
