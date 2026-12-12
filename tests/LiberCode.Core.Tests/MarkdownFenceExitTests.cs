using LiberCode.Core.Composer;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class MarkdownFenceExitTests
{
    [Theory]
    [InlineData("p\n```ts\n|l1\n```", "p\n|l1")]
    [InlineData("p\r\n~~~ts\r\n|  α\r\nsecond\r\n~~~\r\nafter", "p\r\n|  α\r\nsecond\r\nafter")]
    [InlineData("```\n|one\n\n```\n", "|one\n\n")]
    public void RemovesOnlyTheOwnedCompleteFence(string source, string expected)
    {
        var caret = source.IndexOf('|');
        var text = source.Remove(caret, 1);
        var edit = Assert.IsType<MarkdownFenceExit>(MarkdownFenceExit.AtFirstBodyLine(text, caret));
        var result = text[..edit.Start] + "|" + edit.Replacement + text[edit.End..];
        Assert.Equal(expected, result);
    }

    [Theory]
    [InlineData("p\n```ts\n|l1")]
    [InlineData("> ```ts\n|> l1\n> ```")]
    [InlineData("- root\n  ```\n|  body\n  ```")]
    [InlineData("```\nl1\n|l2\n```")]
    [InlineData("```\n|```")]
    [InlineData("```\r|\nl1\r\n```")]
    [InlineData("~~~~\n```ts\n|l1\n```\n~~~~")]
    public void LeavesStructuralAmbiguityAndOrdinaryBackspaceAlone(string source)
    {
        var caret = source.IndexOf('|');
        Assert.Null(MarkdownFenceExit.AtFirstBodyLine(source.Remove(caret, 1), caret));
    }
}
