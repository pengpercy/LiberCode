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
    [InlineData("-   [x] task|\r\nnext", "\r\n- [ ] ")]
    [InlineData("-\t\t[x] task|", "\n- [ ] ")]
    [InlineData("-\t\t[x] |task", "\n- [ ] ")]
    [InlineData("-\t\t[x|] task", null)]
    [InlineData("- [x] |done", "\n- [ ] ")]
    [InlineData("  * [X]\t|任务\r\nnext", "\r\n  * [ ] ")]
    [InlineData("+ [ ] do|ne", "\n+ [ ] ")]
    [InlineData("- [x]|", null)]
    [InlineData("- [x] |", null)]
    [InlineData("- [ ]|", null)]
    [InlineData("- [x|] done", null)]
    [InlineData("- [ ]| task", null)]
    [InlineData("- [x] | task", null)]
    [InlineData("- [x] |\nnext", null)]
    [InlineData("- [x] e|\u0301nd", null)]
    [InlineData("```md\n- [x] |literal", null)]
    public void RecognizesTheWholeCheckboxBeforeSplittingTheTask(string marked, string? added)
    {
        var caret = marked.IndexOf('|');
        Assert.Equal(added, MarkdownBulletContinuation.NewLine(marked.Remove(caret, 1), caret, "\n"));
    }

    [Theory]
    [InlineData("- foo", "\n- ")]
    [InlineData("prior\r\n\t+ item", "\r\n\t+ ")]
    [InlineData("- [x] done", null)]
    [InlineData("- ", null)]
    [InlineData("```md\n- literal", null)]
    public void PlainListContinuationDoesNotChangeTasksOrLiteralLines(string before, string? added) =>
        Assert.Equal(added, MarkdownBulletContinuation.NewLine(before, before.Length, "\n", continueTasks: false));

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
