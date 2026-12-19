using LiberCode.Core.Orchestration;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class MarkdownHeadingClipboardTests
{
    [Theory]
    [InlineData(1, "one\ntwo", "# one two")]
    [InlineData(2, "a\nb", "## a b")]
    [InlineData(3, "a\n#", "### a \\#")]
    public void CopiesEachFrozenMultilineHeadingAsOneLine(int level, string input, string expected) =>
        Assert.Equal(expected, MarkdownHeadingClipboard.Format(level, input));

    [Theory]
    [InlineData(0, "body", null)]
    [InlineData(7, "body", null)]
    [InlineData(1, "  \r\n ", null)]
    [InlineData(2, "a\0b", null)]
    [InlineData(2, "a  \r\n  [b]", "## a \\[b\\]")]
    [InlineData(3, "a #b", "### a #b")]
    public void PreservesLiteralMarkupWithoutCreatingOtherBlocks(int level, string input, string? expected) =>
        Assert.Equal(expected, MarkdownHeadingClipboard.Format(level, input));
}
