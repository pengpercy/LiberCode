using LiberCode.Core.Composer;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class PromptShareLinkTests
{
    [Fact]
    public void CopiesOnlyPromptAndRoundTripsThroughExistingPasteReview()
    {
        var link = Assert.IsType<string>(PromptShareLink.Create("  用 C#? a+b & #标题\r\n\r\n第二段  "));
        Assert.StartsWith("https://app.t3.codes/new?prompt=", link, StringComparison.Ordinal);
        Assert.DoesNotContain('&', link);
        Assert.DoesNotContain('#', link);
        Assert.Equal("  用 C#? a+b & #标题\n\n第二段", PromptSharePreviewParser.Parse(link).Preview?.Body);
    }

    [Fact]
    public void RemovesHiddenCharactersInsteadOfPuttingThemInTheUrl()
    {
        var link = Assert.IsType<string>(PromptShareLink.Create("safe\u202E text"));
        Assert.DoesNotContain("%E2%80%AE", link, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("safe text", PromptSharePreviewParser.Parse(link).Preview?.Body);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(" \r\n ")]
    [InlineData("\u200b")]
    public void DoesNotCreateLinkForNonVisiblePrompt(string? value) =>
        Assert.Null(PromptShareLink.Create(value));

    [Fact]
    public void DoesNotCreateLinkForTooLongOrMalformedPrompt()
    {
        Assert.Null(PromptShareLink.Create(new string('字', PromptSharePreviewParser.MaximumPromptLength + 1)));
        Assert.Null(PromptShareLink.Create("abc" + (char)0xd800));
    }
}
