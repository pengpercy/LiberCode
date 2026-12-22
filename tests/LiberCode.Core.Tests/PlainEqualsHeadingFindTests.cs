using LiberCode.Core.Orchestration;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class PlainEqualsHeadingFindTests
{
    [Fact]
    public void SettledProjectionKeepsBothHeadingLinesAndSkipsOnlyItsStructuralUnderline()
    {
        const string title = "Plan for today\nthen tomorrow";
        const string source = title + "\n===\n\nAfter.";
        Assert.Equal(new[] { title, "After." }, ThreadFind.VisibleMarkdownBlocks(source, plainEqualsHeadings: true));
        Assert.Equal(new[] { title + "\n===", "After." }, ThreadFind.VisibleMarkdownBlocks(source));
    }

    [Theory]
    [InlineData("Plan\n===")]
    [InlineData("Plan\nthen tomorrow\n---")]
    [InlineData("- Plan\nthen tomorrow\n===")]
    [InlineData("Plan\n**then tomorrow**\n===")]
    [InlineData("<div>\n\nPlan\nthen tomorrow\n===\n\n</div>")]
    [InlineData("~~~text\nPlan\nthen tomorrow\n===\n~~~")]
    public void OutOfScopeBlocksKeepTheirExistingProjection(string source)
    {
        Assert.Equal(ThreadFind.VisibleMarkdownBlocks(source), ThreadFind.VisibleMarkdownBlocks(source, plainEqualsHeadings: true));
    }
}
