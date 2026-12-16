using LiberCode.Core.Terminal;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class TerminalPrintedEmphasisWebLinkTests
{
    [Fact]
    public void ExactFrozenEmphasisRowUsesHalfOpenInteriorCellRange()
    {
        const string target = "https://example.com/docs";
        const string output = "**" + target + "**";
        const int width = 80;
        var terminal = new VtScreenBuffer(cols: width, rows: 3);
        terminal.FeedText(output);
        var screen = terminal.GetSnapshot(0);
        var expected = new TerminalPrintedWebLink(new Uri(target), 2, 2 + target.Length);
        Assert.Equal(output, terminal.ExtractText(0, 0, 0, output.Length - 1, 0));
        for (var cell = 0; cell < width; ++cell)
        {
            var link = TerminalPrintedWebLink.AtCell(screen, (0, cell));
            Assert.Equal(cell >= expected.Start && cell < expected.End ? expected : null, link);
            if (link is not null) Assert.Equal(target, link.Uri.AbsoluteUri);
        }
    }

    [Fact]
    public void InternalLiteralStarsSurviveButMalformedWrappersAreNotPromoted()
    {
        const string target = "https://example.com/a*b";
        var terminal = new VtScreenBuffer(cols: 84, rows: 7);
        terminal.FeedText(string.Join("\r\n", new[] {
            "see **" + target + "**",
            "see " + target,
            "**https://example.com/docs*",
            "***https://example.com/docs***",
            "**https://user@example.com/docs**",
            "**https://example.com/docs**tail",
        }));
        var screen = terminal.GetSnapshot(0);
        Assert.Equal(target, TerminalPrintedWebLink.AtCell(screen, (0, 6))?.Uri.AbsoluteUri);
        Assert.Equal(target, TerminalPrintedWebLink.AtCell(screen, (0, 6 + target.Length - 1))?.Uri.AbsoluteUri);
        Assert.Null(TerminalPrintedWebLink.AtCell(screen, (0, 6 + target.Length)));
        Assert.Equal(target, TerminalPrintedWebLink.AtCell(screen, (1, 4))?.Uri.AbsoluteUri);
        for (var row = 2; row < 6; ++row)
            for (var cell = 0; cell < screen.Columns; ++cell)
                Assert.Null(TerminalPrintedWebLink.AtCell(screen, (row, cell)));
    }
}
