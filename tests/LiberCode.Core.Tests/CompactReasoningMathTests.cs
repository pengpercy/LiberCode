using LiberCode.Core.Orchestration;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class CompactReasoningMathTests
{
    [Fact]
    public void PreviewKeepsTheTwoFormulasAsDistinctInlineRanges()
    {
        const string source = "## Reasoning\n\nUse **norm** $|x|$ and \\[x^2\\]";
        var caption = Caption(source);
        Assert.Equal("Reasoning Use norm |x| and x^2", caption.Text);
        Assert.Equal(new[] { "|x|", "x^2" }, caption.Formulas!.Select(range => caption.Text[range]));
    }

    [Theory]
    [InlineData("Literal `$x$` and `\\[x\\]`")]
    [InlineData("Pay $5-$10; set $HOME,$PATH")]
    [InlineData(@"Use \$x\$ or \[1\]")]
    [InlineData("Incomplete $x and \\[y")]
    [InlineData("Break $a\nb$")]
    [InlineData("Open `code $x$")]
    [InlineData("~~~\n$x$\n~~~")]
    [InlineData("[label](https://example.invalid/$x$) `$x$`")]
    [InlineData("Plain. Next sentence $x$")]
    [InlineData("**Title**\n\nOther $x$")]
    public void LiteralOrHiddenTextDoesNotBecomeAFormula(string source)
    {
        var caption = Caption(source);
        Assert.Null(caption.Formulas);
        Assert.Equal(ReasoningActivityProjection.Preview(source, ""), caption.Text);
    }

    [Fact]
    public void CodeMayPrecedeAnIdenticalRealFormulaWithoutMovingItsRange()
    {
        var caption = Caption("Keep `$x$` and $x$");
        Assert.Equal("Keep $x$ and x", caption.Text);
        Assert.Equal(13..14, Assert.Single(caption.Formulas!));
    }

    [Fact]
    public void TruncationNeverFetchesMoreTextToCloseADelimiterOrFillFreedSpace()
    {
        var prefix = new string('a', ReasoningActivityProjection.MaximumPreviewCharacters - 4);
        var full = Caption(prefix + " $x$extra");
        Assert.Null(full.Formulas);
        var end = Caption(prefix + " $x$ tail");
        Assert.Equal(prefix + " x", end.Text);
        Assert.Equal("x", end.Text[Assert.Single(end.Formulas!)]);
        Assert.Null(Caption(prefix + " $xy$").Formulas);
        Assert.Null(Caption("$" + new string('a', 513) + "$").Formulas);
    }

    [Fact]
    public void ALongSummaryHasABoundedNumberOfRuns()
    {
        var caption = Caption(string.Join(" ", Enumerable.Repeat("$x$", 100)));
        Assert.Equal(Enumerable.Repeat("x", 32), caption.Formulas!.Select(range => caption.Text[range]));
        Assert.EndsWith(" $x$", caption.Text, StringComparison.Ordinal);
    }

    private static ReasoningActivityProjection.Caption Caption(string source) =>
        ReasoningActivityProjection.Decorate(source, ReasoningActivityProjection.Preview(source, ""));
}
