using LiberCode.Core.Orchestration;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class PlanProposalDisclosureTests
{
    [Theory]
    [InlineData("\n")]
    [InlineData("\r\n")]
    [InlineData("\r")]
    public void CollapsesAfterTwentyLogicalLinesAndUsesExactTenLinePrefix(string separator)
    {
        string[] lines = Enumerable.Range(1, 21).Select(step => $"- Step {step}").ToArray();
        string shortPlan = string.Join(separator, lines.Take(20));
        Assert.Equal(new(false, shortPlan.Length), PlanProposalDisclosure.Analyze(shortPlan));

        var full = string.Join(separator, lines);
        var result = PlanProposalDisclosure.Analyze(full);
        Assert.True(result.CanCollapse);
        Assert.Equal(string.Join(separator, lines.Take(10)), full[..result.PreviewLength]);
        Assert.False(result.HidesOccurrence(full.IndexOf("- Step 10", StringComparison.Ordinal), "- Step 10".Length));
        Assert.True(result.HidesOccurrence(full.IndexOf("- Step 21", StringComparison.Ordinal), "- Step 21".Length));
        Assert.True(result.HidesOccurrence(result.PreviewLength - 1, 2));
    }

    [Fact]
    public void CharacterThresholdCountsUtf16ButPreviewNeverSplitsAnEmojiSequence()
    {
        var boundary = new string('x', 900);
        Assert.False(PlanProposalDisclosure.Analyze(boundary).CanCollapse);
        const string emoji = "👩‍💻";
        var parts = new string('x', 599) + emoji + new string('z', 302);
        var result = PlanProposalDisclosure.Analyze(parts);
        Assert.True(result.CanCollapse);
        Assert.Equal(599, result.PreviewLength);
        Assert.Equal(new string('x', 599), parts[..result.PreviewLength]);
        Assert.True(result.HidesOccurrence(599, emoji.Length));
        Assert.False(result.HidesOccurrence(-1, emoji.Length));
    }

    [Fact]
    public void MixedSeparatorsAndBlankLinesCannotProduceAnUnboundedLiteralPreview()
    {
        var full = "Start\r\n" + string.Concat(Enumerable.Repeat("\r\n\n\r", 50)) + "End";
        var result = PlanProposalDisclosure.Analyze(full);
        Assert.True(result.CanCollapse);
        Assert.Equal("Start", full[..result.PreviewLength]);
        Assert.True(result.HidesOccurrence(full.IndexOf("End", StringComparison.Ordinal), 3));
        Assert.False(result.HidesOccurrence(0, 0));
    }

    [Fact]
    public void LeadingBlankLinesCannotFormAnOversizedPreview()
    {
        var full = new string('\n', 101) + "Only content";
        var result = PlanProposalDisclosure.Analyze(full);
        Assert.True(result.CanCollapse);
        Assert.Equal(0, result.PreviewLength);
        Assert.True(result.HidesOccurrence(101, "Only content".Length));
    }
}
