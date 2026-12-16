using LiberCode.Core.Terminal;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class TerminalLogicalLinkTests
{
    [Fact]
    public void FrozenWrappedLineFromEitherPhysicalRowHasExactTextAndHalfOpenOffsets()
    {
        const string first = "see https://example.com/a";
        const string second = "/bc?x=1";
        TerminalCell[] Row(string value) => value.PadRight(first.Length)
            .Select(ch => new TerminalCell(ch, 0, 0, TerminalCellFlags.None)).ToArray();
        var screen = new TerminalRenderSnapshot(first.Length, 4, 0, 0, false, 0,
            [Row("prompt> "), Row(first), Row(second), Row("done")])
        {
            RowWraps = [default, new(false, first.Length), new(true, null), default]
        };
        var expected = new[]
        {
            new TerminalLogicalSegment(1, first, 0, first.Length),
            new TerminalLogicalSegment(2, second, first.Length, first.Length + second.Length)
        };
        foreach (var row in new[] { 1, 2 })
        {
            var line = Assert.IsType<TerminalLogicalLine>(TerminalLogicalLink.Collect(screen, row));
            Assert.Equal(first + second, line.Text);
            Assert.Equal(expected, line.Segments);
        }

        var web = Assert.IsType<TerminalLogicalLink>(TerminalLogicalLink.AtCell(screen, (1, 8)));
        Assert.Equal("https://example.com/a/bc?x=1", web.Text);
        Assert.Equal(new TerminalLinkCell(1, 4), web.Start);
        Assert.Equal(new TerminalLinkCell(2, second.Length - 1), web.End);
        Assert.Equal(web, TerminalLogicalLink.AtCell(screen, (2, 4)));
        Assert.Equal(web.Uri, TerminalPrintedWebLink.AtCell(screen, (2, 4))?.Uri);
    }

    [Fact]
    public void DoesNotJoinHardLineBreaksOrGuessWhenSnapshotIsClipped()
    {
        var terminal = new VtScreenBuffer(20, 5);
        terminal.FeedText("https://example.\r\ncom/reference");
        Assert.Null(TerminalLogicalLink.AtCell(terminal.GetSnapshot(0), (1, 4)));
        terminal.ClearAll();
        terminal.FeedText("https://example.com/" + "reference\r\nrow3\r\nrow4\r\nrow5\r\nrow6");
        Assert.Null(TerminalLogicalLink.AtCell(terminal.GetSnapshot(0), (0, 4)));
        Assert.Equal("https://example.com/reference", TerminalLogicalLink.AtCell(terminal.GetSnapshot(1), (1, 4))?.Text);
    }

    [Theory]
    [InlineData("https://alice:secret@example.com/reference")]
    [InlineData("https://alice@example.com/reference")]
    public void RejectsPrintedCredentialsInARealPhysicalWrap(string text)
    {
        var terminal = new VtScreenBuffer(20, 5);
        terminal.FeedText(text);
        var snapshot = terminal.GetSnapshot(0);
        Assert.True(TerminalLogicalLink.IsSoftWrapped(snapshot, 1));
        Assert.Null(TerminalPrintedWebLink.AtCell(snapshot, (0, 4)));
        Assert.Null(TerminalPrintedWebLink.AtCell(snapshot, (1, 4)));
    }

    [Fact]
    public void AmbiguousEllipsisAtTheMarginIsNotReinterpretedButSingleDomainDotCanWrap()
    {
        var terminal = new VtScreenBuffer(40, 5);
        const string dots = "https://example.com/docs...";
        var padding = 40 - dots.Length;
        terminal.FeedText(new string(' ', padding) + dots + "x");
        var snapshot = terminal.GetSnapshot(0);
        Assert.True(TerminalLogicalLink.IsSoftWrapped(snapshot, 1));
        Assert.Null(TerminalPrintedWebLink.AtCell(snapshot, (0, padding + 8)));
        Assert.Null(TerminalPrintedWebLink.AtCell(snapshot, (1, 0)));

        terminal.ClearAll();
        const string first = "https://example.";
        padding = 40 - first.Length;
        terminal.FeedText(new string(' ', padding) + first + "com/reference");
        snapshot = terminal.GetSnapshot(0);
        Assert.Equal("https://example.com/reference", TerminalPrintedWebLink.AtCell(snapshot, (1, 4))?.Uri.AbsoluteUri);
    }
}
