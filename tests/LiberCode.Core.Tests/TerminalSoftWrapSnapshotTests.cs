using LiberCode.Core.Terminal;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class TerminalSoftWrapSnapshotTests
{
    [Fact]
    public void OnlyAutomaticWrapIsMarkedAndWidePrewrapOmitsThePaddingCell()
    {
        var terminal = new VtScreenBuffer(20, 5);
        terminal.FeedText(new string('a', 20));
        Assert.Empty(terminal.GetSnapshot(0).RowWraps);
        terminal.FeedText("b\r\n" + new string('c', 19) + "猫");
        var wraps = terminal.GetSnapshot(0).RowWraps;
        Assert.Equal(new TerminalRowWrap(false, 20), wraps[0]);
        Assert.Equal(new TerminalRowWrap(true, null), wraps[1]);
        Assert.Equal(new TerminalRowWrap(false, 19), wraps[2]);
        Assert.Equal(new TerminalRowWrap(true, null), wraps[3]);

        var hard = new VtScreenBuffer(20, 5);
        hard.FeedText(new string('a', 20) + "\r\nb");
        Assert.Empty(hard.GetSnapshot(0).RowWraps);
    }

    [Fact]
    public void SoftWrapSurvivesAcrossHistoryBoundaryWithoutLinkingUnrelatedRows()
    {
        var terminal = new VtScreenBuffer(20, 5);
        terminal.FeedText(new string('a', 20) + "b\r\nrow3\r\nrow4\r\nrow5\r\nrow6");
        Assert.Equal(1, terminal.GetSnapshot(0).ScrollbackCount);
        Assert.Equal(new TerminalRowWrap(true, null), terminal.GetSnapshot(0).RowWraps[0]);
        var scrolled = terminal.GetSnapshot(1);
        Assert.Equal(new TerminalRowWrap(false, 20), scrolled.RowWraps[0]);
        Assert.Equal(new TerminalRowWrap(true, null), scrolled.RowWraps[1]);
        Assert.Equal('a', scrolled.Lines[0][19].Char);
        Assert.Equal('b', scrolled.Lines[1][0].Char);
        terminal.Resize(21, 5);
        Assert.Empty(terminal.GetSnapshot(1).RowWraps);
    }

    [Fact]
    public void AddressedOverwriteInvalidatesStaleAutoWrap()
    {
        var terminal = new VtScreenBuffer(20, 5);
        terminal.FeedText(new string('a', 20) + "b");
        Assert.NotEmpty(terminal.GetSnapshot(0).RowWraps);
        terminal.FeedText("\u001b[1;1HZ");
        Assert.Empty(terminal.GetSnapshot(0).RowWraps);
    }

    [Fact]
    public void AddressedOutputDoesNotJoinOldTextLeftInTheDestinationRow()
    {
        var terminal = new VtScreenBuffer(20, 5);
        terminal.FeedText("\u001b[2;1HOLD\u001b[1;1Hhttps://example.com/x");
        var snapshot = terminal.GetSnapshot(0);
        Assert.Equal("xLD", new string(snapshot.Lines[1].Take(3).Select(cell => cell.Char).ToArray()));
        Assert.Empty(snapshot.RowWraps);
        Assert.Null(TerminalPrintedWebLink.AtCell(snapshot, (0, 5)));
    }

}
