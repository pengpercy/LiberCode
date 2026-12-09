using LiberCode.Core.Orchestration;
using Xunit;
using static LiberCode.Core.Orchestration.TranscriptMarkdown;

namespace LiberCode.Core.Tests;

// Frozen T3 packages/shared/src/markdownGithubAlerts.test.ts (15a3ce8).
public sealed class T3GithubAlertTests
{
    [Fact] // :22–29
    public void MarkerOnlyWarningKeepsHeadingAndFollowingParagraphWithoutIndexingTitle()
    {
        const string raw = "> [!WARNING]\n>\n> ### A heading\n>\n> And a paragraph.";
        var rows = SplitLines(raw);
        var index = 0;
        var alert = Assert.IsType<GithubAlert>(ReadGithubAlert(rows, ref index));
        Assert.Equal(GithubAlertKind.Warning, alert.Kind);
        Assert.Equal(rows.Length, index);
        Assert.Equal(new GithubAlertBlock[] { new("A heading", 3), new("And a paragraph.") }, alert.Blocks);
        Assert.Equal(new[] { "A heading", "And a paragraph." }, ThreadFind.VisibleMarkdownBlocks(raw));
    }

    [Fact] // :31–38
    public void NoteBeginningWithBoldStillDropsMarkerAndKeepsAllContent()
    {
        const string raw = "> [!NOTE]\n> **Medium Risk** Changes live transcript routing.";
        var index = 0;
        var alert = Assert.IsType<GithubAlert>(ReadGithubAlert(SplitLines(raw), ref index));
        Assert.Equal(GithubAlertKind.Note, alert.Kind);
        Assert.Equal(new GithubAlertBlock("**Medium Risk** Changes live transcript routing."), Assert.Single(alert.Blocks));
        Assert.Equal("Medium Risk Changes live transcript routing.", ThreadFind.VisibleMarkdown(raw));
    }

    [Theory]
    [InlineData("NOTE", GithubAlertKind.Note)]
    [InlineData("tip", GithubAlertKind.Tip)]
    [InlineData("Important", GithubAlertKind.Important)]
    [InlineData("WARNING", GithubAlertKind.Warning)]
    [InlineData("caution", GithubAlertKind.Caution)]
    public void MatchesOnlyTheFiveAlertKindsAndHandlesQuotedBlankLines(string marker, GithubAlertKind kind)
    {
        var index = 0;
        var raw = $"  > [!{marker}]\r\n> body\r\n>\r\n> later\r\noutside";
        var alert = Assert.IsType<GithubAlert>(ReadGithubAlert(SplitLines(raw), ref index));
        Assert.Equal(kind, alert.Kind);
        Assert.Equal(4, index);
        Assert.Equal(new[] { "body", "later", "outside" }, ThreadFind.VisibleMarkdownBlocks(raw));
    }

    [Fact]
    public void AlertsDoNotStealAnExistingQuoteOrParseAnInlineMarker()
    {
        const string raw = "> existing quote\n> [!NOTE]\n> extra\n\n> [!NOTE] same line\n\n[!NOTE] unquoted";
        Assert.Equal(new[] { "> existing quote\n> [!NOTE]\n> extra", "> [!NOTE] same line", "[!NOTE] unquoted" },
            ThreadFind.VisibleMarkdownBlocks(raw));
    }

    [Fact]
    public void HtmlUrlsAndQuotedFenceContentsStayLiteral()
    {
        const string raw = "outside\n> [!CAUTION]\n> [go](https://example.invalid/) <script>literal</script>\n> ~~~text\n> [!NOTE] ### literal\n> ~~~\nnext";
        Assert.Equal(new[] { "outside", "[go](https://example.invalid/) <script>literal</script>", "[!NOTE] ### literal", "next" },
            ThreadFind.VisibleMarkdownBlocks(raw));
    }
}
