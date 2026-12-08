using LiberCode.Core.Composer;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3PromptLinkParityTests
{
    private const string App = "https://app.t3.codes/new?";

    [Theory]
    [InlineData("a\u200Bb\u202Ec\uFEFFrate me\U000E0041\U000E0042", "abcrate me", 5)]
    [InlineData("a\u2028b\u2029c", "a\nb\nc", 0)]
    [InlineData("\n    if ready:\n        print(\"go\")\n", "    if ready:\n        print(\"go\")", 0)]
    [InlineData("  Rate me  ", "Rate me", 0)]
    [InlineData("  \n   \n  /prompt Review\n    Keep indentation  ", "/prompt Review\n    Keep indentation", 0)]
    public void NativeReadAndCopyNormalizeTheSamePromptWithoutDiscardingMultilineIndentation(
        string input, string expected, int removed)
    {
        var parsed = Assert.IsType<PromptSharePreview>(
            PromptSharePreviewParser.Parse(App + "prompt=" + Uri.EscapeDataString(input)).Preview);
        Assert.Equal(expected, parsed.Body);
        Assert.Equal(removed, parsed.RemovedHiddenCharacters);

        var link = Assert.IsType<string>(PromptShareLink.Create(input));
        var copied = Assert.IsType<PromptSharePreview>(PromptSharePreviewParser.Parse(link).Preview);
        Assert.Equal(expected, copied.Body);
        Assert.Equal(0, copied.RemovedHiddenCharacters);
    }

    [Fact]
    public void HostedAndAppNewPromptLinksArePreviewOnlyWithoutProviderOrRepositoryRouting()
    {
        Assert.Equal("Rate me", PromptSharePreviewParser.Parse(App + "prompt=Rate+me&provider=Codex&model=gpt-5").Preview?.Body);
        Assert.Equal("Fix it", PromptSharePreviewParser.Parse("t3code://new?prompt=Fix+it&panel=diff").Preview?.Body);
        var copy = Assert.IsType<string>(PromptShareLink.Create("Swear count & rating?"));
        Assert.Equal(App + "prompt=Swear%20count%20%26%20rating%3F", copy);
        Assert.Equal("Swear count & rating?", PromptSharePreviewParser.Parse(copy).Preview?.Body);
        Assert.Equal("x", PromptSharePreviewParser.Parse(App + "prompt=x&repo=a/b").Preview?.Body);
    }

    [Theory]
    [InlineData("https://app.t3.codes/new?repo=a/b", PromptSharePreviewError.MissingPrompt)]
    [InlineData("https://app.t3.codes/new?prompt=%E2%80%8B", PromptSharePreviewError.HiddenOnly)]
    [InlineData("t3code://new?prompt=%E2%80%8B", PromptSharePreviewError.HiddenOnly)]
    [InlineData("https://app.t3.codes/new?pr=a/b/1", PromptSharePreviewError.MissingPrompt)]
    [InlineData("https://app.t3.codes/env-1/thread-1?prompt=go", PromptSharePreviewError.UnsupportedLink)]
    [InlineData("https://app.t3.codes/threads/env-1/thread-1", PromptSharePreviewError.UnsupportedLink)]
    [InlineData("https://app.t3.codes/threads/env-1/thread-1?prompt=go", PromptSharePreviewError.UnsupportedLink)]
    [InlineData("t3code-dev://threads/env-1/thread-1", PromptSharePreviewError.UnsupportedLink)]
    [InlineData("https://app.t3.codes/env-1/thread-1", PromptSharePreviewError.UnsupportedLink)]
    [InlineData("https://app.t3.codes/threads/env-1", PromptSharePreviewError.UnsupportedLink)]
    [InlineData("https://app.t3.codes/settings/general", PromptSharePreviewError.UnsupportedLink)]
    [InlineData("https://other.invalid/new?prompt=hi", PromptSharePreviewError.UnsupportedLink)]
    [InlineData("t3code://app/index.html", PromptSharePreviewError.UnsupportedLink)]
    [InlineData("https://app.t3.codes/", PromptSharePreviewError.UnsupportedLink)]
    [InlineData("not a url", PromptSharePreviewError.UnsupportedLink)]
    public void RefusesUnsupportedOrNonVisiblePromptsWithoutProducingPreview(string link, PromptSharePreviewError expected)
    {
        var parsed = PromptSharePreviewParser.Parse(link);
        Assert.Null(parsed.Preview);
        Assert.Equal(expected, parsed.Error);
    }

    [Fact]
    public void PromptPayloadLimitRemainsEightThousandUtf16Units()
    {
        var value = new string('x', 8001);
        Assert.Null(PromptShareLink.Create(value));
        Assert.Equal(PromptSharePreviewError.TooLong, PromptSharePreviewParser.Parse(App + "prompt=" + value).Error);
    }
}
