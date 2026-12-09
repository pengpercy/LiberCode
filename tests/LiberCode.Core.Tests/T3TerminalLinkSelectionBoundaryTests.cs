using Xunit;
using LiberCode.Core.Terminal;

namespace LiberCode.Core.Tests;

public sealed class T3TerminalLinkSelectionBoundaryTests
{
    [Theory]
    [InlineData(@"error at src\index.ts:12: failed", @"src\index.ts:12")]
    [InlineData("see C:/Users/someone/project/src/file.ts:42 for details", "C:/Users/someone/project/src/file.ts:42")]
    [InlineData("see \"src/my contact@support.vue:12:3\".", "src/my contact@support.vue:12:3")]
    [InlineData("**https://example.invalid/docs**", "https://example.invalid/docs")]
    [InlineData("src/main.ts(42,7): diagnostic", "src/main.ts(42,7)")]
    public void ManualCellSelectionCopiesTheLiteralVisibleSpanInEitherDirection(string rendered, string selected)
    {
        var buffer = new VtScreenBuffer(cols: 100, rows: 3);
        buffer.FeedText(rendered);
        var start = rendered.IndexOf(selected, StringComparison.Ordinal);
        Assert.True(start >= 0);
        var end = start + selected.Length - 1;
        Assert.Equal(selected, buffer.ExtractText(0, start, 0, end, 0));
        Assert.Equal(selected, buffer.ExtractText(0, end, 0, start, 0));
    }

    [Fact]
    public void SelectionAcrossNativePhysicalRowsKeepsTheBreakRatherThanReconstructingALink()
    {
        const string first = "see https://example.invalid/a";
        const string second = "/bc?x=1";
        var columns = first.Length;
        var buffer = new VtScreenBuffer(cols: columns, rows: 4);
        buffer.FeedText("prompt> \r\n" + first + second + "\r\ndone");

        Assert.Equal(first, buffer.ExtractText(1, 0, 1, columns - 1, 0));
        Assert.Equal(second, buffer.ExtractText(2, 0, 2, second.Length - 1, 0));
        Assert.Equal(first + "\n" + second, buffer.ExtractText(1, 0, 2, second.Length - 1, 0));
        Assert.Equal(first + "\n" + second, buffer.ExtractText(2, second.Length - 1, 1, 0, 0));
    }
}
