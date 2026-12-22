using LiberCode.Core.Terminal;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class TerminalRetainedSelectionTests
{
    [Fact]
    public void PrimarySelectionIncludesDisplacedHistoryAndTrimsOnlyHardLinePadding()
    {
        var screen = new VtScreenBuffer(cols: 20, rows: 5);
        screen.FeedText("oldest  \r\nsecond\r\nthird\r\n\r\nword   \r\ntail\u00A0  \r\n\r\n");
        Assert.True(screen.ScrollbackCount > 0);
        var selected = Assert.IsType<VtScreenBuffer.RetainedSelection>(screen.CaptureRetainedSelection());
        Assert.Equal("oldest\nsecond\nthird\n\nword\ntail\u00A0", selected.Text);
        Assert.Equal(5, selected.LastRow);
        Assert.Equal(4, selected.LastColumn);
        Assert.Equal(screen.GetSnapshot(0).RetainedSelectionVersion, selected.Version);
    }

    [Fact]
    public void SoftWrapKeepsVisibleSpacesAndDoesNotCopyUnusedWideCellPadding()
    {
        var screen = new VtScreenBuffer(cols: 20, rows: 5);
        var start = new string('x', 18);
        var wide = new string('z', 19);
        screen.FeedText(start + "  y\r\n" + wide + "界e\u0301");
        var selected = Assert.IsType<VtScreenBuffer.RetainedSelection>(screen.CaptureRetainedSelection());
        Assert.Equal(start + "  y\n" + wide + "界e\u0301", selected.Text);
    }

    [Fact]
    public void AlternateScreenAndOtherBuffersCannotReusePrimaryCaptureEvenAfterReturn()
    {
        var screen = new VtScreenBuffer(cols: 20, rows: 5);
        var peer = new VtScreenBuffer(cols: 20, rows: 5);
        var primaryText = string.Join("\n", Enumerable.Range(0, 8).Select(n => $"primary {n}"));
        screen.FeedText(primaryText.Replace("\n", "\r\n", StringComparison.Ordinal));
        Assert.True(screen.ScrollbackCount > 0);
        var primary = Assert.IsType<VtScreenBuffer.RetainedSelection>(screen.CaptureRetainedSelection());
        screen.FeedText("\u001b[?1049hAlt only");
        var alt = Assert.IsType<VtScreenBuffer.RetainedSelection>(screen.CaptureRetainedSelection());
        Assert.Equal("Alt only", alt.Text);
        Assert.False(screen.IsCurrentRetainedSelection(primary));
        Assert.False(peer.IsCurrentRetainedSelection(alt));
        screen.FeedText("\u001b[?1049l");
        Assert.False(screen.IsCurrentRetainedSelection(alt));
        Assert.False(screen.IsCurrentRetainedSelection(primary));
        Assert.Equal(primaryText, screen.CaptureRetainedSelection()!.Text);
    }

    [Fact]
    public void EmptyFeedAndNoOpResizeDoNotInvalidateTheOwnedCapture()
    {
        var screen = new VtScreenBuffer(cols: 20, rows: 5);
        Assert.Null(screen.CaptureRetainedSelection());
        screen.FeedText("start");
        var start = Assert.IsType<VtScreenBuffer.RetainedSelection>(screen.CaptureRetainedSelection());
        screen.Feed([]);
        screen.Resize(20, 5);
        Assert.True(screen.IsCurrentRetainedSelection(start));
        screen.FeedText(" next");
        Assert.False(screen.IsCurrentRetainedSelection(start));
        var next = Assert.IsType<VtScreenBuffer.RetainedSelection>(screen.CaptureRetainedSelection());
        screen.FeedHostStatusLine("status");
        Assert.False(screen.IsCurrentRetainedSelection(next));
        var status = Assert.IsType<VtScreenBuffer.RetainedSelection>(screen.CaptureRetainedSelection());
        screen.Resize(21, 5);
        Assert.False(screen.IsCurrentRetainedSelection(status));
        var resized = Assert.IsType<VtScreenBuffer.RetainedSelection>(screen.CaptureRetainedSelection());
        screen.ClearAll();
        Assert.False(screen.IsCurrentRetainedSelection(resized));
        Assert.Null(screen.CaptureRetainedSelection());
    }
}
