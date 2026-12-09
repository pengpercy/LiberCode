using LiberCode.Core.Orchestration;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3NativeMarkdownImageFenceBoundaryTests
{
    // Frozen T3 Mobile Nitro markdownDocument.test.ts:126,137. All paths are inert.
    [Theory]
    [InlineData("```", "\n")]
    [InlineData("~~~", "\r\n")]
    public void ImageSyntaxInsideFenceStaysLiteralUntilWhitespaceOnlyCloser(string marker, string newline)
    {
        const string fencedImage = "![In code](./literal-fixture.png)";
        const string nextImage = "![After code](./standalone-fixture.png)";
        var source = string.Join(newline, marker + "md", marker + "not-a-close", fencedImage,
            marker + " \t", nextImage);
        var lines = TranscriptMarkdown.SplitLines(source);
        var cursor = 0;
        var block = Assert.IsType<TranscriptMarkdown.FencedCodeBlock>(
            TranscriptMarkdown.ReadFenceBlock(lines, ref cursor));
        Assert.True(block.IsClosed);
        Assert.Equal("md", block.Language);
        Assert.Equal(marker + "not-a-close\n" + fencedImage, block.Text);
        Assert.Equal(4, cursor);
        Assert.True(TranscriptMarkdown.TryReadStandaloneImage(lines[cursor], out var label, out var target));
        Assert.Equal("After code", label);
        Assert.Equal("./standalone-fixture.png", target);
        Assert.Equal(new[] { block.Text }, ThreadFind.VisibleMarkdownBlocks(source).ToArray());
    }
}
