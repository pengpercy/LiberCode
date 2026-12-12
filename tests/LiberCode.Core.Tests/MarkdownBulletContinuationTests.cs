using LiberCode.Core.Composer;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class MarkdownBulletContinuationTests
{
    [Theory]
    [InlineData("- foo", "\n- ")]
    [InlineData("  * foo", "\n  * ")]
    [InlineData("prior\r\n\t+ item", "\r\n\t+ ")]
    [InlineData("- [x] done", "\n- [ ] ")]
    public void ContinuesTheExactBulletAndIndent(string before, string added) =>
        Assert.Equal(added, MarkdownBulletContinuation.NewLine(before, before.Length, "\n"));

    [Theory]
    [InlineData("ordinary prose")]
    [InlineData("- ")]
    [InlineData("- [ ] ")]
    [InlineData("* * *")]
    [InlineData("```md\n- literal")]
    [InlineData("1. ordered")]
    public void LeavesUnrelatedMarkdownToTheNativeEditor(string before) =>
        Assert.Null(MarkdownBulletContinuation.NewLine(before, before.Length, "\n"));
}
