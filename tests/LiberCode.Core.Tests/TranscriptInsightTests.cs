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
}
