using LiberCode.Core.Composer;
using LiberCode.Core.Orchestration;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class MarkdownThirdEnterTests
{
    [Theory]
    [InlineData("```\nflush()\n\n|", "```\nflush()\n```\n|")]
    [InlineData("```ts\n  x\n  \n  |\n````\nend", "```ts\n  x\n````\n|\nend")]
    [InlineData("~~~~go\r\nα\r\n\t\r\n  |", "~~~~go\r\nα\r\n~~~~\r\n|")]
    [InlineData("p\r\n~~~go\r\nα\r\n\r\n|\r\n ~~~~  \r\nend", "p\r\n~~~go\r\nα\r\n ~~~~  \r\n|\r\nend")]
    [InlineData("````js\n```\n\n|", "````js\n```\n````\n|")]
    [InlineData("~~~\nx\n\n|\n~~~", "~~~\nx\n~~~\n|")]
    [InlineData("```\nx\n```\n~~~\ny\n\n|", "```\nx\n```\n~~~\ny\n~~~\n|")]
    public void ExitsAfterTwoBodyBreaksOnly(string source, string expected)
    {
        var caret = source.IndexOf('|');
        var text = source.Remove(caret, 1);
        var edit = Assert.IsType<MarkdownFenceExit>(MarkdownFenceExit.AtTrailingBlankLines(text, caret));
        Assert.Equal(expected, text[..edit.Start] + edit.Replacement + "|" + text[edit.End..]);
    }

    [Theory]
    [InlineData("ordinary prose\n\n|")]
    [InlineData("```\n\n|")]
    [InlineData("```\nx\n |")]
    [InlineData("```\nx\n\n|\nmore\n```")]
    [InlineData("```\nx\n\n|rest")]
    [InlineData("````\nx\n\n|\n```")]
    [InlineData("~~~\nx\n\n|\n```")]
    [InlineData("~~~\nx\n\n|\n~~~bad")]
    [InlineData("~~~\nx\n~~~\n\n|")]
    [InlineData("~~~\r\nx\r\n\r|\n")]
    [InlineData("- item\n  ```\nx\n\n|")]
    [InlineData("> ```\n> x\n\n|")]
    [InlineData("```a`b\nx\n\n|")]
    public void LeavesOtherEditorContextsAlone(string source)
    {
        var caret = source.IndexOf('|');
        Assert.Null(MarkdownFenceExit.AtTrailingBlankLines(source.Remove(caret, 1), caret));
    }

    [Fact]
    public void ClosingTheBlockMustFitWithinTheDraftLimit()
    {
        var text = "```\n" + new string('x', ComposerSubmissionValidator.ProviderTurnLimit - 9) + "\n\n";
        Assert.NotNull(MarkdownFenceExit.AtTrailingBlankLines(text, text.Length));
        text = text.Insert(4, "x");
        Assert.Null(MarkdownFenceExit.AtTrailingBlankLines(text, text.Length));
    }
}
