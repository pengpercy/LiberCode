using LiberCode.Core.Composer;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class MarkdownCodeIndentationTests
{
    [Theory]
    [InlineData("```js\nfunction f() {\n  body()|\n```", "\n  ")]
    [InlineData("~~~js\r\n\t  body()|\r\n~~~", "\r\n\t  ")]
    [InlineData("````\n  first\n```\n  still inside|", "\n  ")]
    [InlineData("plain\n  prose|", null)]
    [InlineData("```js\n  body()\n```\n  prose|", null)]
    [InlineData("    ```\n  not a fence|", null)]
    [InlineData("```js\n  body()\n  ```|", null)]
    [InlineData("```js\nno spaces|\n```", null)]
    [InlineData("```js|\n  body()\n```", null)]
    public void IndentsOnlyTheCurrentLineWithinAnActualFence(string marked, string? replacement)
    {
        var caret = marked.IndexOf('|');
        Assert.Equal(replacement, MarkdownCodeIndentation.NewLine(marked.Remove(caret, 1), caret, "\n"));
    }
}
