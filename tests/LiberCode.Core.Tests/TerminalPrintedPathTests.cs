using LiberCode.Core.Terminal;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class TerminalPrintedPathTests
{
    [Fact] // Frozen ghostty/surface.test.ts:556; reciprocal wraps come from the actual VT.
    public void PreservesPrintedPathAndHttpsTextAndInclusiveCellRanges()
    {
        var vt = new VtScreenBuffer(cols: 20, rows: 8);
        // The native VT has a 20-column minimum; pad to preserve the frozen split glyphs.
        vt.FeedText("    https://example.com/reference\r\n~/project/file\r\nC:\\repo\\file.ts\r\n    PS C:\\repo\\dir 1\\test> ");
        var screen = vt.GetSnapshot(0);
        Assert.Equal(20, screen.Columns);
        Assert.Equal(new TerminalRowWrap(false, 20), screen.RowWraps[0]);
        Assert.True(screen.RowWraps[1].IsContinuation);
        Assert.Equal(new TerminalRowWrap(false, 20), screen.RowWraps[4]);
        Assert.True(screen.RowWraps[5].IsContinuation);
        var url = TerminalLogicalLink.AtCell(screen, (0, 12));
        Assert.Equal("https://example.com/reference", url?.Text);
        Assert.Equal(new TerminalLinkCell(0, 4), url?.Start);
        Assert.Equal(new TerminalLinkCell(1, 12), url?.End);
        Assert.Equal(url, TerminalLogicalLink.AtCell(screen, (1, 4)));
        Assert.Equal("~/project/file", TerminalPrintedPath.AtCell(screen, (2, 2))?.Text);
        Assert.Equal("C:\\repo\\file.ts", TerminalPrintedPath.AtCell(screen, (3, 4))?.Text);
        var prompt = new TerminalPrintedPath("C:\\repo\\dir 1\\test", new(4, 7), new(5, 4));
        Assert.Equal(prompt, TerminalPrintedPath.AtCell(screen, (4, 17)));
        Assert.Equal(prompt, TerminalPrintedPath.AtCell(screen, (5, 2)));
        Assert.Null(TerminalPrintedPath.AtCell(screen, (5, 5)));
        Assert.Null(TerminalPrintedPath.AtCell(screen, (5, 6)));
    }

    [Theory]
    [InlineData("    PS C:\\repo\\dir 1\r\n\\test> ")]
    [InlineData("PS C:\\repo\\..\\test> ")]
    [InlineData("PS \\\\server\\dir> ")]
    [InlineData("PS C:relative\\test> ")]
    [InlineData("C:\\repo\\test:alternate ")]
    [InlineData("~/./file")]
    [InlineData("notes C:\\repo\\file.ts")]
    public void IncompleteForeignAndHardBreakShapesAreNotCopied(string source)
    {
        var vt = new VtScreenBuffer(cols: 20, rows: 6);
        vt.FeedText(source);
        var screen = vt.GetSnapshot(0);
        for (var row = 0; row < screen.Lines.Length; row++)
            for (var col = 0; col < screen.Columns; col++)
                Assert.Null(TerminalPrintedPath.AtCell(screen, (row, col)));
    }
}
