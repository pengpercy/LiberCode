using LiberCode.Core.Orchestration;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3ComposerEditorMentionsBoundaryTests
{
    [Theory]
    [InlineData("Inspect @AGENTS.md please", "AGENTS.md", "@AGENTS.md", 8, ComposerInlineTokenKind.Mention)]
    [InlineData("""Inspect @"My File.md" please""", "My File.md", """@"My File.md" """, 8, ComposerInlineTokenKind.Mention)]
    [InlineData("Inspect [package.json](path/to/package.json) before continuing", "path/to/package.json",
        "[package.json](path/to/package.json)", 8, ComposerInlineTokenKind.Mention)]
    [InlineData("Use $review-follow-up please", "review-follow-up", "$review-follow-up", 4, ComposerInlineTokenKind.Skill)]
    public void RecognizedProjectionTokensLeaveAuthoredAdjacentTextUnchanged(
        string draft, string value, string expectedToken, int start, ComposerInlineTokenKind kind)
    {
        var source = expectedToken.TrimEnd();
        var end = start + source.Length;
        var token = Assert.Single(ComposerInlineTokens.Collect(draft));
        Assert.Equal(new(kind, value, source, start, end), token);
        Assert.Equal(draft, draft[..token.Start] + token.Source + draft[token.End..]);
        Assert.Equal(' ', draft[token.End]);
    }

    [Theory]
    [InlineData("Read [the docs](https://example.com/docs) first")]
    [InlineData("Read [package.json](https://example.com/package.json) first")]
    [InlineData("Read [package.json](http://example.com/package.json) first")]
    public void OrdinaryWebLinksRemainLiteralInTheNativeFileMentionPreview(string draft)
    {
        Assert.Empty(ComposerInlineTokens.Collect(draft));
        Assert.Equal(draft, ComposerInlineTokens.FileLinksToPlainText(draft));
    }
}
