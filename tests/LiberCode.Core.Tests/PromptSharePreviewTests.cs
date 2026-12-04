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
    [Theory]
    [InlineData("é")]
    [InlineData("🇨🇳")]
    [InlineData("👍🏽")]
    public void TitleBoundaryNeverSplitsAWholeCharacterAndTheBodyStaysComplete(string cluster)
    {
        var fitting = new string('x', PromptSharePreviewParser.MaximumTitleLength - cluster.Length) + cluster;
        var tooWide = "x" + fitting;
        var fitPreview = Assert.IsType<PromptSharePreview>(
            PromptSharePreviewParser.Parse("t3code://new?prompt=" + Uri.EscapeDataString(fitting + "\nMore")).Preview);
        Assert.Equal(fitting, fitPreview.Title);
        Assert.Equal(fitting + "\nMore", fitPreview.Body);

        var widePreview = Assert.IsType<PromptSharePreview>(
            PromptSharePreviewParser.Parse("t3code://new?prompt=" + Uri.EscapeDataString(tooWide + "\nMore")).Preview);
        Assert.Equal("x" + fitting[..^cluster.Length], widePreview.Title);
        Assert.Equal(tooWide + "\nMore", widePreview.Body);
    }

    [Fact]
    public void APathologicallyLongFirstCharacterIsRefusedRatherThanReturningABrokenTitle()
    {
        var body = "e" + new string('́', PromptSharePreviewParser.MaximumTitleLength) + " rest";
        var parsed = PromptSharePreviewParser.Parse("t3code://new?prompt=" + Uri.EscapeDataString(body));
        Assert.Equal(PromptSharePreviewError.TooLong, parsed.Error);
        Assert.Null(parsed.Preview);
    }

    [Theory]
    [InlineData("%ED%A0%80")] // encoded surrogate
    [InlineData("%F0%9F%91")] // truncated four-byte scalar
    [InlineData("%C0%AF")]    // overlong UTF-8
    public void RejectsMalformedPercentUnicodeWithoutPartialPreview(string encoded)
    {
        var parsed = PromptSharePreviewParser.Parse("t3code://new?prompt=valid-prefix" + encoded + "suffix");
        Assert.Equal(PromptSharePreviewError.MalformedLink, parsed.Error);
        Assert.Null(parsed.Preview);
    }

    [Fact]
    public void RawInvalidSurrogateIsRefusedAndExactLengthSupplementaryPromptIsLossless()
    {
        var broken = PromptSharePreviewParser.Parse("t3code://new?prompt=prefix" + (char)0xd800 + "suffix");
        Assert.Equal(PromptSharePreviewError.MalformedLink, broken.Error);
        Assert.Null(broken.Preview);
        var exact = new string('中', PromptSharePreviewParser.MaximumPromptLength - 2) + "😀";
        var accepted = Assert.IsType<PromptSharePreview>(
            PromptSharePreviewParser.Parse("t3code://new?prompt=" + exact).Preview);
        Assert.Equal(exact, accepted.Body);
        var rejected = PromptSharePreviewParser.Parse("t3code://new?prompt=" + exact + "Z");
        Assert.Equal(PromptSharePreviewError.TooLong, rejected.Error);
        Assert.Null(rejected.Preview);
    }
}
