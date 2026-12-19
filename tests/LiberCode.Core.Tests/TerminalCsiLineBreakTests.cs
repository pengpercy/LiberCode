using System.Text;
using LiberCode.Core.Terminal;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class TerminalCsiLineBreakTests
{
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void InProgressAndDiscardedCsiExecuteLineBreaksWithoutPrintingSequence(bool replace, bool oversized)
    {
        var screen = new VtScreenBuffer(40, 10);
        screen.Feed(Encoding.ASCII.GetBytes("ROW\u001b[" + (oversized ? new string('3', 320) : "3")));
        screen.Feed("\r"u8);
        Assert.Equal("ROW", ReadRow(screen, 0));
        Assert.Empty(ReadRow(screen, 1));
        screen.Feed("\n1"u8);
        Assert.Empty(ReadRow(screen, 1));
        if (replace) screen.Feed("\u001b["u8);
        screen.Feed("mREADY"u8);
        Assert.Equal("ROW", ReadRow(screen, 0));
        Assert.Equal("READY", ReadRow(screen, 1));
        if (replace || oversized) Assert.Equal(0u, screen.GetSnapshot(0).Lines[1][0].Fg);
        else Assert.NotEqual(0u, screen.GetSnapshot(0).Lines[1][0].Fg);
    }

    [Fact]
    public void CsiLineBreakRecoveryDoesNotTurnIgnoredControlStringPayloadIntoLayout()
    {
        var screen = new VtScreenBuffer(40, 10);
        screen.Feed("ROW\u001bPignored\r\nwrapper\u001b\\NEXT"u8);
        Assert.Equal("ROWNEXT", ReadRow(screen, 0));
        Assert.Empty(ReadRow(screen, 1));
    }

    private static string ReadRow(VtScreenBuffer screen, int row) =>
        new string(screen.GetSnapshot(0).Lines[row].Select(cell => cell.Char).ToArray()).TrimEnd('\0', ' ');
}
