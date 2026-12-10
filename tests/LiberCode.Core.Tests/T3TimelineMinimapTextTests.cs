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
}
