using LiberCode.Core.Orchestration;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class TranscriptMarkdownFenceTests
{
    [Fact]
    public void FencesHonorMarkerWidthBlankSuffixAndLanguageToken()
    {
        var lines = TranscriptMarkdown.SplitLines("  ````csharp title=Sample.cs\r\n  first();\r\n```\r\n~~~~~\r\n```` not a closer\r\n   ````` \t\r\nNext");
        var actual = TranscriptMarkdown.ReadFence(lines[0]);
        Assert.Equal(new TranscriptMarkdown.CodeFence('`', 4, 2, "csharp"), actual);
        var row = 0;
        Assert.Equal("first();\n```\n~~~~~\n```` not a closer",
            TranscriptMarkdown.ReadFenceBody(lines, actual!.Value, ref row));
        Assert.Equal("Next", lines[row]);
    }

    [Theory]
    [InlineData("~~~sh\r\necho 1\r", "echo 1")]
    [InlineData("~~~sh\r\necho 1\r\n", "echo 1")]
    [InlineData("~~~sh\r\necho 1\r\n\r\n", "echo 1\n")]
    [InlineData("~~~sh\necho 1\n~~~", "echo 1")]
    [InlineData("~~~sh\necho 1\n~~", "echo 1\n~~")]
    public void LiveFenceBodyHandlesCrLfSplitAndDoesNotAddAFalseBlankLine(string source, string code)
    {
        var lines = TranscriptMarkdown.SplitLines(source);
        var fence = TranscriptMarkdown.ReadFence(lines[0]);
        Assert.Equal(new TranscriptMarkdown.CodeFence('~', 3, 0, "sh"), fence);
        var row = 0;
        Assert.Equal(code, TranscriptMarkdown.ReadFenceBody(lines, fence!.Value, ref row));
        Assert.Equal(lines.Length, row);
    }

    [Theory]
    [InlineData("\n", false)]
    [InlineData("\n", true)]
    [InlineData("\r\n", false)]
    [InlineData("\r\n", true)]
    [InlineData("\r", false)]
    [InlineData("\r", true)]
    public void RealFenceClosureIsIndependentOfNewlineEncoding(string eol, bool closed)
    {
        var source = string.Join(eol, closed ? new[] { "```sh", "echo hi", "```" } : new[] { "```sh", "echo hi" }) + eol;
        var row = 0;
        var lines = TranscriptMarkdown.SplitLines(source);
        var fence = Assert.IsType<TranscriptMarkdown.FencedCodeBlock>(TranscriptMarkdown.ReadFenceBlock(lines, ref row));
        Assert.Equal(new TranscriptMarkdown.FencedCodeBlock("sh", "echo hi", 0, closed), fence);
    }

    [Theory]
    [InlineData("```", "")]
    [InlineData("```text", "text")]
    public void UnquotedFenceAfterQuoteStartsItsOwnBlock(string outer, string language)
    {
        var source = $"> ```mermaid\r\n> graph TD\r\n>   A --> B\r\n{outer}\r\n<fixture>\r\n```";
        var lines = TranscriptMarkdown.SplitLines(source);
        var row = 0;
        Assert.Equal(new TranscriptMarkdown.FencedCodeBlock("mermaid", "graph TD\n  A --> B", 1, false),
            TranscriptMarkdown.ReadFenceBlock(lines, ref row));
        Assert.Equal(3, row);
        Assert.Equal(new TranscriptMarkdown.FencedCodeBlock(language, "<fixture>", 0, true),
            TranscriptMarkdown.ReadFenceBlock(lines, ref row));
        Assert.Equal(["graph TD\n  A --> B", "<fixture>"], ThreadFind.VisibleMarkdownBlocks(source).ToArray());
    }

    [Fact]
    public void OnlyCloserAtTheSameQuoteDepthFinishesTheBlock()
    {
        const string source = "> > ```text\r> > alpha\r> > > ```\r> > \r> > omega\r> > ```\rAfter";
        var lines = TranscriptMarkdown.SplitLines(source);
        var row = 0;
        Assert.Equal(new TranscriptMarkdown.FencedCodeBlock("text", "alpha\n> ```\n\nomega", 2, true),
            TranscriptMarkdown.ReadFenceBlock(lines, ref row));
        Assert.Equal("After", lines[row]);
    }

    [Fact]
    public void SearchUsesTheSameFenceAndInlineBacktickRulesAsNativeRendering()
    {
        const string source = "Intro ``some`literal``\r\n\r\n~~~js\r\nif (**value**) {}\r\n```\r\n~~~\r\n\r\n```inline``` remains a paragraph";
        Assert.Equal(["Intro some`literal", "if (**value**) {}\n```", "inline remains a paragraph"],
            ThreadFind.VisibleMarkdownBlocks(source).ToArray());
        Assert.Null(TranscriptMarkdown.ReadFence("```inline``` remains a paragraph"));
        Assert.Null(TranscriptMarkdown.ReadFence("    ```sh"));
    }
}
