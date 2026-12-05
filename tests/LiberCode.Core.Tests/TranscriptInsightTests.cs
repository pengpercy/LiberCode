using LiberCode.Core.Orchestration;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class TranscriptInsightTests
{
    [Fact]
    public void SkipsQuoteLazyOpenerAndKeepsDifferentlyIndentedStandaloneCalloutTogether()
    {
        const string source = "> quote\n★ Insight ───\n\n  ★ Insight ───\nfirst\n\n- second\n  ───\n\noutside";
        Assert.Equal(["> quote\n★ Insight ───", "Insight\nfirst\n\n- second", "outside"],
            ThreadFind.VisibleMarkdownBlocks(source).ToArray());
    }

    [Fact]
    public void TheOpeningRuleInFencedCodeDoesNotCreateAnInsightAndFenceInnerRuleDoesNotCloseIt()
    {
        const string source = "~~~txt\n★ Insight ───\n~~~\n\n`★ Insight ───`\r\nfirst\r\n````txt\r\n───\r\n```\r\n````\r\n" +
            "[item](https://example.invalid/)\r\n<script>inert</script>\r\n`───`\r\n\r\noutside";
        Assert.Equal(["★ Insight ───", "Insight\nfirst\n````txt\n───\n```\n````\n[item](https://example.invalid/)\n<script>inert</script>", "outside"],
            ThreadFind.VisibleMarkdownBlocks(source).ToArray());
    }

    [Theory]
    [InlineData("★ Insight ──\none", "★ Insight ──\none")]
    [InlineData("★ Insight ───\r\none\r\n", "Insight\none")]
    [InlineData("  ★ Insight ───\nfirst\n───\nsecond", "Insight\nfirst\n───\nsecond")]
    [InlineData("★ Insight ───\none\n───a", "Insight\none\n───a")]
    [InlineData("\uFEFF★ Insight ───\none\n───", "Insight\none")]
    public void SaturatesOnlyCompleteStandaloneRulesAndPreservesOpenStreamText(string source, string expected) =>
        Assert.Equal(expected, Assert.Single(ThreadFind.VisibleMarkdownBlocks(source)));

    [Fact]
    public void CancellingWhileReadingAnInsightDoesNotReturnAPartialSearchPayload()
    {
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        var lines = TranscriptMarkdown.SplitLines("★ Insight ───\nBody\n───");
        var row = 0;
        Assert.Throws<OperationCanceledException>(() => TranscriptMarkdown.ReadInsight(lines, ref row, cancelled.Token));
    }

    [Fact]
    public void ExplicitInnerQuotesStayWithTheirCalloutAndFindOnlyTheirVisiblePayload()
    {
        const string source = "★ Insight ───\nIntro\n> first\n>> [x](https://example.invalid/)\n> last\nDone\n───\nOutside";
        Assert.Equal(["Insight\nIntro", "first", "[x](https://example.invalid/)", "last", "Done", "Outside"],
            ThreadFind.VisibleMarkdownBlocks(source).ToArray());
        var index = 0;
        Assert.Equal([0, 1, 2, 1, 0],
            TranscriptMarkdown.ReadInsight(TranscriptMarkdown.SplitLines(source), ref index)!.Select(part => part.QuoteDepth));
    }

    [Fact]
    public void AQuotedFenceDoesNotTurnMoreQuoteCharactersOrTheOuterRuleIntoContent()
    {
        const string source = "★ Insight ───\n> ````txt\n> > this stays code\n> ───\n> ```\n───\nAfter";
        Assert.Equal(["Insight", "````txt\n> this stays code\n───\n```", "After"],
            ThreadFind.VisibleMarkdownBlocks(source).ToArray());
    }

    [Fact]
    public void AQuotedInsightLikeMarkerOutsideAnInsightIsOrdinaryText()
    {
        const string source = "> ★ Insight ───\n> Body\n> ───\n\nAfter";
        Assert.Equal(["> ★ Insight ───\n> Body\n> ───", "After"], ThreadFind.VisibleMarkdownBlocks(source).ToArray());
    }
}
