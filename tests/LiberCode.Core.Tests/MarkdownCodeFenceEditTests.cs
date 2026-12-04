using LiberCode.Core.Composer;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class MarkdownCodeFenceEditTests
{
    [Fact]
    public void ReversedSelectionWrapsCompleteCombinedCharactersAndPreservesLiteralCode()
    {
        const string code = "e\u0301\r\n````👩‍💻";
        const string prefix = "left ";
        const string suffix = " right";
        var text = prefix + code + suffix;
        var edit = MarkdownCodeFenceEdit.Create(text, prefix.Length + code.Length - 1, prefix.Length + 1, "\n");

        Assert.Equal(prefix.Length, edit.Start);
        Assert.Equal(prefix.Length + code.Length, edit.End);
        Assert.Equal("\r\n`````\r\n" + code + "\r\n`````\r\n", edit.Replacement);
        Assert.Equal(code, Apply(text, edit)[edit.ContentStart..edit.ContentEnd]);
    }

    [Theory]
    [InlineData("x\r\nfoo\nbar", 4, "\n")]
    [InlineData("x\r\nfoo\nbar", 9, "\n")]
    [InlineData("x\nfoo\r\nbar", 4, "\r\n")]
    [InlineData("x\rfoo", 4, "\r")]
    [InlineData("foo", 2, "\r\n")]
    public void NewFencesUseTheLocalLineEnding(string text, int caret, string eol)
    {
        var edit = MarkdownCodeFenceEdit.Create(text, caret, caret, "\r\n");
        Assert.Equal(caret, edit.Start);
        Assert.Equal(eol + "```" + eol + eol + "```" + eol, edit.Replacement);
        Assert.Equal(edit.ContentStart, edit.ContentEnd);
    }

    [Theory]
    [InlineData("a\r\nb", 2, 3)]
    [InlineData("aé\u0301b", 2, 3)]
    [InlineData("a😀b", 2, 3)]
    public void CaretInsideAnIndivisibleUnitSnapsForward(string text, int caret, int afterUnit)
    {
        var edit = MarkdownCodeFenceEdit.Create(text, caret, caret, "\n");
        Assert.Equal(afterUnit, edit.Start);
        Assert.Equal(afterUnit, edit.End);
        var output = Apply(text, edit);
        Assert.StartsWith(text[..afterUnit], output);
        Assert.EndsWith(text[afterUnit..], output);
    }

    [Fact]
    public void CarriageReturnLinefeedIsNotSplitBySelection()
    {
        const string text = "x\r\ny";
        var edit = MarkdownCodeFenceEdit.Create(text, 2, 3, "\n");
        Assert.Equal(1, edit.Start);
        Assert.Equal(3, edit.End);
        Assert.Equal("\r\n", Apply(text, edit)[edit.ContentStart..edit.ContentEnd]);
    }

    private static string Apply(string text, MarkdownCodeFenceEdit edit) =>
        text[..edit.Start] + edit.Replacement + text[edit.End..];
}
