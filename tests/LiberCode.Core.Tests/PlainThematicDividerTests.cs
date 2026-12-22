using LiberCode.Core.Orchestration;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class PlainThematicDividerTests
{
    [Fact]
    public void SettledProjectionKeepsBothClosedParagraphsButNotTheirStructuralDivider()
    {
        const string source = "a\n\n---\n\nb";
        Assert.Equal(new[] { "a", "b" }, ThreadFind.VisibleMarkdownBlocks(source, plainThematicDividers: true));
        Assert.Equal(new[] { "a", "---", "b" }, ThreadFind.VisibleMarkdownBlocks(source));
    }

    [Theory]
    [InlineData("Heading\n---")]
    [InlineData("a\n\n----\n\nb")]
    [InlineData("a---b")]
    [InlineData("<div>\n\na\n\n---\n\nb\n\n</div>")]
    [InlineData("~~~text\n---\n~~~")]
    public void OtherHyphensAndCodeKeepTheirExistingVisibleProjection(string source)
    {
        Assert.Equal(ThreadFind.VisibleMarkdownBlocks(source),
            ThreadFind.VisibleMarkdownBlocks(source, plainThematicDividers: true));
    }
}
