using LiberCode.Core.Composer;
using LiberCode.Core.Orchestration;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class MarkdownTypedCloserTests
{
    [Fact]
    public void ExplanationStartsOutsideTheTypedTypeScriptFence()
    {
        const string source = "```ts\nconst a = 1\n```";
        var exit = Assert.IsType<MarkdownFenceExit>(MarkdownFenceExit.AtTypedCloser(source, source.Length - 3, source.Length));
        var result = source[..exit.Start] + exit.Replacement + "explain this" + source[exit.End..];
        Assert.Equal("```ts\nconst a = 1\n```\nexplain this", result);
        var lines = TranscriptMarkdown.SplitLines(result);
        var line = 0;
        Assert.Equal(new TranscriptMarkdown.FencedCodeBlock("ts", "const a = 1", 0, true),
            TranscriptMarkdown.ReadFenceBlock(lines, ref line));
        Assert.Equal(3, line);
        Assert.Equal("explain this", lines[line]);
    }

    [Theory]
    [InlineData("```\n```|\nnext", 3, "\n")]
    [InlineData("~~~sh\r\nls\r\n~~~~|\r\nnext", 4, "\r\n")]
    [InlineData("```\na\n```\n~~~\nb\n~~~|", 3, "\n")]
    [InlineData("````\n```\n````|", 4, "\n")]
    public void LeavesTheCloserAndAnyFollowingLineIntact(string value, int count, string newline)
    {
        var caret = value.IndexOf('|');
        var source = value.Remove(caret, 1);
        Assert.Equal(new MarkdownFenceExit(caret, caret, newline),
            MarkdownFenceExit.AtTypedCloser(source, caret - count, caret));
    }

    [Theory]
    [InlineData("```", 0, 3)]
    [InlineData("abc\n```", 4, 7)]
    [InlineData("```\n~~~", 4, 7)]
    [InlineData("````\n```", 5, 8)]
    [InlineData("```\n```text", 4, 7)]
    [InlineData("```\n````", 5, 8)]
    [InlineData("```\n``x", 4, 7)]
    [InlineData("```\n``", 4, 6)]
    [InlineData("```\n```\n```", 8, 11)]
    [InlineData("  ```\n```", 6, 9)]
    [InlineData("> ```\n```", 6, 9)]
    [InlineData("```\n```", 4, 9)]
    [InlineData("```\n```", -1, 7)]
    public void RejectsUnpairedOrPartialClosingLines(string source, int start, int caret) =>
        Assert.Null(MarkdownFenceExit.AtTypedCloser(source, start, caret));
}
