using LiberCode.Core.Composer;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class MarkdownOrderedListIndentTests
{
    [Theory]
    [InlineData("1. parent\n2. child", "1. parent\n   1. child")]
    [InlineData("10. parent\n11. child", "10. parent\n    1. child")]
    [InlineData("  10) parent\r\n  11) child", "  10) parent\r\n      1) child")]
    public void KeepsExactChildPositionWhileNesting(string text, string expected)
    {
        var originalCaret = text.IndexOf("child", StringComparison.Ordinal) + 2;
        var edit = Assert.IsType<MarkdownOrderedIndentEdit>(MarkdownOrderedListIndent.NestFirstChild(text, originalCaret));
        Assert.Equal(expected, text[..edit.Start] + edit.Replacement + text[edit.End..]);
        Assert.Equal(expected.IndexOf("child", StringComparison.Ordinal) + 2, edit.Caret);
    }

    [Theory]
    [InlineData("prose\n1. child")]
    [InlineData("1. parent\n2) child")]
    [InlineData("    1. parent\n    2. child")]
    [InlineData("```md\n1. parent\n2. child")]
    [InlineData("1. parent\n2. child\n3. following")]
    [InlineData("1. parent\n2. child\n   1. descendant")]
    public void DoesNotRetargetCodeOrExistingListHierarchy(string text)
    {
        var caret = text.IndexOf("child", StringComparison.Ordinal) + 2;
        Assert.Null(MarkdownOrderedListIndent.NestFirstChild(text, caret));
    }
}
