using LiberCode.Core.Orchestration;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3TimelineMinimapTextTests
{
    [Fact]
    public void ShowsLiteralQuoteAndAuthoredLinkNamesWithoutResolvingDestinations()
    {
        const string input = "The cache misses on a cold start.\nWhere do [README.md](t3-context://v1/file/readme) and [math.ts](src/math.ts) cover this?";
        Assert.Equal("The cache misses on a cold start. Where do README.md and math.ts cover this?",
            UserMessagePresentation.MinimapText(input));
        const string literalCode = "`[math.ts](src/math.ts)` and ![alt](fixture.png)";
        Assert.Equal(literalCode, UserMessagePresentation.MinimapText(literalCode));
    }

    [Fact]
    public void KeepsSingleTildesAndDoesNotSplitSurrogatePairs()
    {
        const string input = "Deploy takes 2~3 days, review 4~5 days";
        Assert.Equal(input, UserMessagePresentation.MinimapText(input));
        var nearLimit = new string('x', 179);
        Assert.Equal(nearLimit + "…", UserMessagePresentation.MinimapText(nearLimit + "😀after"));
    }

    [Fact]
    public void FrozenSentQuoteContextChipAndFileLinkUseOnlyTheirVisibleText()
    {
        const string quote = "The cache misses on a cold start.";
        var marker = Quote(quote);
        var authored = marker + "\nWhere do [README.md](t3-context://v1/file/readme) and [math.ts](src/math.ts) cover this?";

        Assert.Equal("The cache misses on a cold start. Where do README.md and math.ts cover this?",
            UserMessagePresentation.MinimapText(authored));
        Assert.Equal("Open the docs or math.ts.",
            UserMessagePresentation.MinimapText("Open [the docs](https://docs.example.invalid/) or [math.ts](src/math.ts)."));
        Assert.Equal("`" + marker + "`", UserMessagePresentation.MinimapText("`" + marker + "`"));
    }

    [Fact]
    public void QuotePreviewClipsTheVisibleTextAtACompleteUtf16Boundary()
    {
        var prefix = new string('x', 179);
        var marker = Quote(prefix + "😀after");

        Assert.Equal(prefix + "…", UserMessagePresentation.MinimapText(marker + " trailing prose"));
    }

    [Theory]
    [InlineData("[Assistant quote](t3-citation://v1/environment-test/thread-test/message-test)")]
    [InlineData("[Assistant quote](t3-citation://v1/environment-test/thread-test/message-test")]
    public void InvalidQuoteDoesNotExposeTheInternalDestination(string marker)
    {
        var preview = UserMessagePresentation.MinimapText(marker);

        Assert.StartsWith("Assistant quote", preview);
        Assert.DoesNotContain("t3-citation:", preview, StringComparison.Ordinal);
        Assert.DoesNotContain("thread-test", preview, StringComparison.Ordinal);
        Assert.DoesNotContain("message-test", preview, StringComparison.Ordinal);
    }

    private static string Quote(string text) => Assert.IsType<string>(
        new AssistantQuoteLink("env-1", "thread-1", "assistant-1", new(text, 0, text.Length, "", "")).Serialize());
}
