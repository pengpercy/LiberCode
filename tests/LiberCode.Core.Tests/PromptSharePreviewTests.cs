using LiberCode.Core.Composer;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class PromptSharePreviewTests
{
    [Theory]
    [InlineData("https://app.t3.codes/new")]
    [InlineData("t3code://new")]
    public void ExtractsVisibleTitleAndBodyWithoutApplyingRoutingMetadata(string target)
    {
        var result = PromptSharePreviewParser.Parse(target +
            "?repo=owner%2Frepo&provider=example&command=untrusted&prompt=Review+%E8%BF%99%2B%E4%B8%AA%0D%0A%09before%E2%80%8Bafter#ignored");
        Assert.Equal(PromptSharePreviewError.None, result.Error);
        Assert.Equal(new PromptSharePreview("Review 这+个", "Review 这+个\n\tbeforeafter", 1), result.Preview);
    }

    [Theory]
    [InlineData("https://app.t3.codes.evil.invalid/new?prompt=hello", PromptSharePreviewError.UnsupportedLink)]
    [InlineData("https://app.t3.codes@offline.invalid/new?prompt=hello", PromptSharePreviewError.UnsupportedLink)]
    [InlineData("https://name@app.t3.codes/new?prompt=hello", PromptSharePreviewError.UnsupportedLink)]
    [InlineData("t3code://threads/a/b?prompt=hello", PromptSharePreviewError.UnsupportedLink)]
    [InlineData("t3code://new?command=untrusted", PromptSharePreviewError.MissingPrompt)]
    [InlineData("t3code://new?prompt=++", PromptSharePreviewError.MissingPrompt)]
    [InlineData("t3code://new?prompt=%E2%80%AE%00", PromptSharePreviewError.HiddenOnly)]
    [InlineData("t3code://new?prompt=first&%70rompt=second", PromptSharePreviewError.MalformedLink)]
    [InlineData("t3code://new?prompt=%", PromptSharePreviewError.MalformedLink)]
    [InlineData("t3code://new?prompt=%FF", PromptSharePreviewError.MalformedLink)]
    public void RejectsUnsupportedEmptyHiddenOrMalformedInputWithoutReturningPreview(string input, PromptSharePreviewError error)
    {
        var result = PromptSharePreviewParser.Parse(input);
        Assert.Equal(error, result.Error);
        Assert.Null(result.Preview);
    }

    [Fact]
    public void BoundsRawInputDecodedBodyAndTitleWithoutSplittingSurrogatePairs()
    {
        var valid = new string('中', PromptSharePreviewParser.MaximumPromptLength);
        var exact = PromptSharePreviewParser.Parse("t3code://new?prompt=" + Uri.EscapeDataString(valid));
        Assert.Equal(valid, exact.Preview?.Body);
        Assert.Equal(PromptSharePreviewError.TooLong, PromptSharePreviewParser.Parse("t3code://new?prompt=" + valid + "a").Error);
        Assert.Equal(PromptSharePreviewError.TooLong, PromptSharePreviewParser.Parse(new string('a', PromptSharePreviewParser.MaximumLinkLength + 1)).Error);
        var titleCut = new string('x', PromptSharePreviewParser.MaximumTitleLength - 1);
        var text = titleCut + "😀\nDetails";
        var preview = Assert.IsType<PromptSharePreview>(PromptSharePreviewParser.Parse("t3code://new?prompt=" + Uri.EscapeDataString(text)).Preview);
        Assert.Equal(titleCut, preview.Title);
        Assert.Equal(text, preview.Body);
    }
}
