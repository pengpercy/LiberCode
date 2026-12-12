using LiberCode.Core.Composer;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class MarkdownOrderedListContinuationTests
{
    [Theory]
    [InlineData("1. fo|obar", "1. fo\n2. |obar")]
    [InlineData("1. a|", "1. a\n2. |")]
    [InlineData("1) a|", "1) a\n2) |")]
    [InlineData("1. a|\n2. b\n\n3. untouched", "1. a\n2. |\n3. b\n\n3. untouched")]
    [InlineData("1. a|\n2. b\n1) other list\n3. untouched", "1. a\n2. |\n3. b\n1) other list\n3. untouched")]
    [InlineData("08) fo|obar\r\n09) next\r\n10) last", "08) fo\r\n09) |obar\r\n10) next\r\n11) last")]
    [InlineData("  1. a|\n     1. child\n  2. b\n3. parent", "  1. a\n  2. |\n     1. child\n  3. b\n3. parent")]
    [InlineData("1. a|\n   ```\n2. literal\n   ```", "1. a\n2. |\n   ```\n2. literal\n   ```")]
    [InlineData("1. [x] done|", "1. [x] done\n2. [ ] |")]
    [InlineData("999999999. last|", "999999999. last\n999999999. |")]
    public void SplitAndRenumberWithinOneList(string withCaret, string expected)
    {
        var text = withCaret.Replace("|", "");
        var edit = Assert.IsType<MarkdownOrderedIndentEdit>(
            MarkdownOrderedListIndent.ContinueAtCaret(text, withCaret.IndexOf('|'), "\n"));
        var result = text[..edit.Start] + edit.Replacement + text[edit.End..];
        Assert.Equal(expected, result.Insert(edit.Caret, "|"));
    }

    [Theory]
    [InlineData("1234567890. foo|")]
    [InlineData("    1. code|")]
    [InlineData("~~~md\n1. code|")]
    [InlineData("1|. marker")]
    [InlineData("1. [|x] task")]
    [InlineData("1. e|\u0301")]
    [InlineData("1. item\r|\n2. other")]
    public void NoRewriteInsideLiteralsMarkersOrTextElements(string withCaret) =>
        Assert.Null(MarkdownOrderedListIndent.ContinueAtCaret(withCaret.Replace("|", ""), withCaret.IndexOf('|'), "\n"));
}
