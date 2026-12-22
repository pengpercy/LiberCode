using LiberCode.Core.Terminal;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3TerminalSurfaceGridBoundaryTests
{
    [Fact]
    public void IdenticalAndChangedPassiveRedrawsUpdateVisibleCellsWithoutMutatingPastSnapshots()
    {
        const string initial = "* Working |";
        const string newer = "* Working /";
        var buffer = new VtScreenBuffer(cols: 20, rows: 3);
        buffer.FeedText(initial);
        var captured = buffer.GetSnapshot(0);

        buffer.FeedText("\r\u001b[2K" + initial);
        Assert.Equal(initial, buffer.ExtractText(0, 0, 0, initial.Length - 1, 0));
        buffer.FeedText("\r\u001b[2K" + newer);
        Assert.Equal(newer, buffer.ExtractText(0, 0, 0, newer.Length - 1, 0));
        Assert.Equal('|', captured.Lines[0][initial.Length - 1].Char);
        Assert.Equal('/', buffer.GetSnapshot(0).Lines[0][newer.Length - 1].Char);
    }

    [Fact]
    public void AlternateGridScrollChangesVisibleRowCoordinatesAndNeverCreatesScrollback()
    {
        var buffer = new VtScreenBuffer(cols: 20, rows: 5);
        var lines = string.Join("\r\n", Enumerable.Range(0, 10).Select(index => $"row {index}"));
        buffer.FeedText("\u001b[?1049h\u001b[H" + lines);
        var before = buffer.GetSnapshot(0);
        Assert.Equal(5, before.Rows);
        Assert.Equal(20, before.Columns);
        Assert.Equal("row 5", buffer.ExtractText(0, 0, 0, 4, 0));

        buffer.FeedText("\r\nrow 10\r\nrow 11");
        var after = buffer.GetSnapshot(0);
        Assert.Equal(0, after.ScrollbackCount);
        Assert.Equal("row 7", buffer.ExtractText(0, 0, 0, 4, 0));
        Assert.Equal("row 11", buffer.ExtractText(4, 0, 4, 5, 0));
        Assert.Equal('5', before.Lines[0][4].Char);
    }

    [Fact]
    public void AlternateScreenHasNoLocalPageScrollHistory()
    {
        var buffer = new VtScreenBuffer(cols: 20, rows: 5);
        buffer.FeedText("row 0\r\nrow 1\r\nrow 2\r\nrow 3\r\nrow 4\r\nrow 5");
        Assert.True(buffer.ScrollbackCount > 0);

        buffer.FeedText("\u001b[?1049h");
        Assert.Equal(0, buffer.ScrollbackCount);

        buffer.FeedText("\u001b[?1049l");
        Assert.True(buffer.ScrollbackCount > 0);
    }
}
