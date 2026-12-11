using LiberCode.Core.Terminal;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class TerminalDragRowTests
{
    [Fact]
    public void AlternateScreenAnchorFollowsTheActualRowAndNeverResolvesAnEvictedRow()
    {
        var buffer = new VtScreenBuffer(24, 10);
        buffer.FeedText("\x1b[?1049h\x1b[H" + string.Join("\r\n", Enumerable.Range(0, 10).Select(i => $"row {i}")));
        var start = Assert.IsType<VtScreenBuffer.DragRowAnchor>(buffer.CaptureDragRow(6, 0));
        var stale = Assert.IsType<VtScreenBuffer.DragRowAnchor>(buffer.CaptureDragRow(0, 0));
        Assert.Equal(6, buffer.FindDragRow(start, 0));
        buffer.FeedText("\r\nrow 10\r\nrow 11");
        Assert.Equal(0, buffer.GetSnapshot(0).ScrollbackCount);
        Assert.Equal(4, buffer.FindDragRow(start, 0));
        Assert.Null(buffer.FindDragRow(stale, 0));
        var edge = buffer.CaptureDragEndRow(100, 0, out var visibleRow);
        Assert.Equal(9, visibleRow);
        Assert.Equal(9, buffer.FindDragRow(edge, 0));
        buffer.FeedText("\x1b[?1049l\x1b[?1049h");
        Assert.Null(buffer.FindDragRow(start, 0));
    }

    [Fact]
    public void AFullScreenClearNeverRevivesTheOldSelectionInANewFrame()
    {
        var buffer = new VtScreenBuffer(24, 10);
        buffer.FeedText("line");
        var start = Assert.IsType<VtScreenBuffer.DragRowAnchor>(buffer.CaptureDragRow(0, 0));
        buffer.ClearAll();
        buffer.FeedText("line");
        Assert.Null(buffer.FindDragRow(start, 0));
    }
}
