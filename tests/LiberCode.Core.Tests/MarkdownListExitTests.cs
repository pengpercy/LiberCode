using LiberCode.Core.Composer;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class MarkdownListExitTests
{
    [Theory]
    [InlineData("1. foo\n2. |", "1. foo\n|")]
    [InlineData("- |", "|")]
    [InlineData("1)\t|", "|")]
    [InlineData("- [ ] |", "|")]
    [InlineData("* [ ] |", "|")]
    [InlineData("1. [x] a\n2. [ ] |", "1. [x] a\n|")]
    [InlineData("1. parent\n   1. child\n      1. |", "1. parent\n   1. child\n   2. |")]
    [InlineData("1. parent\n   1. child\n   2. |", "1. parent\n   1. child\n2. |")]
    [InlineData("1. parent\n   1. child\n2. |", "1. parent\n   1. child\n|")]
    [InlineData("* [x] done\r\n  - |", "* [x] done\r\n* [ ] |")]
    [InlineData("08) parent\r\n\t- |\r\n09) next\r\n2. untouched", "08) parent\r\n09) |\r\n10) next\r\n2. untouched")]
    [InlineData("1. [X] done\n   + |\n\n2. untouched", "1. [X] done\n2. [ ] |\n\n2. untouched")]
    [InlineData("- item\n\n  * |", "- item\n\n|")]
    public void LeavesOneLevelAndKeepsTheRestOfTheDraft(string before, string expected)
    {
        var text = before.Replace("|", "");
        var edit = Assert.IsType<MarkdownOrderedIndentEdit>(
            MarkdownOrderedListIndent.ExitEmptyAtCaret(text, before.IndexOf('|')));
        var result = text[..edit.Start] + edit.Replacement + text[edit.End..];
        Assert.Equal(expected, result.Insert(edit.Caret, "|"));
    }

    [Theory]
    [InlineData("- |body")]
    [InlineData("1. [x] done |")]
    [InlineData("~~~md\n- |")]
    [InlineData("    1. |")]
    [InlineData("1234567890. |")]
    [InlineData("- [ ]|")]
    [InlineData("+ [a] |")]
    [InlineData("1. \r|\n")]
    [InlineData("1. parent\n   - | suffix")]
    public void NeverRemovesContentOrLiteralCode(string before) =>
        Assert.Null(MarkdownOrderedListIndent.ExitEmptyAtCaret(before.Replace("|", ""), before.IndexOf('|')));
}
