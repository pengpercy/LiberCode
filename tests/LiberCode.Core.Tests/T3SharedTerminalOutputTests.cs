using System.Text;
using LiberCode.Core.Terminal;
using Xunit;

namespace LiberCode.Core.Tests;

// T3 15a3ce8 packages/shared/src/terminalOutput.test.ts, native visible cells rather than shared wire history.
public sealed class T3SharedTerminalOutputTests
{
    [Fact] // :26–32
    public void CjkRedrawUsesTerminalColumnWidthsEvenWhenSplitInsideUtf8()
    {
        EachCut("12345\r进度", screen => Assert.Equal("进度5", Text(screen)));
    }

    [Fact] // :36–38 with native CRLF
    public void CarriageReturnProgressKeepsOnlyTheCurrentFrame()
    {
        var screen = new VtScreenBuffer(80, 6);
        screen.FeedText("[1/3]");
        screen.FeedText("\r[2/3]");
        screen.FeedText("\r[3/3] done\r\nnext");
        Assert.Equal("[3/3] done\nnext", Text(screen));
    }

    [Fact] // :49–53 observed cells, not a serialized pending field
    public void SplitCrLfMovesOneRowAndStartsNextLineAtColumnZero()
    {
        var screen = new VtScreenBuffer(80, 6);
        screen.FeedText("one\r");
        screen.FeedText("\ntwo\r\n");
        Assert.Equal("one\ntwo", Text(screen));
        Assert.Equal(2, screen.GetSnapshot(0).CursorRow);
        Assert.Equal(0, screen.GetSnapshot(0).CursorCol);
    }

    [Fact] // :55–58
    public void SplitSgrIsNotDisplayedBeforeCompletion()
    {
        var screen = new VtScreenBuffer(80, 6);
        screen.FeedText("red: \u001b[3");
        Assert.Equal("red:", Text(screen));
        Assert.Equal(5, screen.GetSnapshot(0).CursorCol);
        screen.FeedText("1mR\u001b[0m");
        Assert.Equal("red: R", Text(screen));
        Assert.Equal(0x01000001u, screen.GetSnapshot(0).Lines[0][5].Fg);
    }

    [Theory] // :60–62
    [InlineData("\u001b[38:2::12:34:56m")]
    [InlineData("\u001b[38:2:12:34:56m")]
    [InlineData("\u001b[38;2:0:12:34:56m")]
    public void ColonRgbPreservesTheThreeRealChannelsAcrossEverySplit(string sgr)
    {
        EachCut(sgr + "R", screen =>
        {
            Assert.Equal("R", Text(screen));
            Assert.Equal(0x020C2238u, screen.GetSnapshot(0).Lines[0][0].Fg);
        });
    }

    [Fact] // :95–100
    public void OscStringContentStaysOutOfVisibleTextAtEveryByteBoundary()
    {
        EachCut("a\u001b]0;" + new string('t', 100) + "\u0007b", screen => Assert.Equal("ab", Text(screen)));
        EachCut("a\u001b]0;" + new string('t', 80) + "\u001b\\b", screen => Assert.Equal("ab", Text(screen)));
    }

    [Fact] // :40–47, preserving interactive VT CRLF semantics.
    public void MovesUpAndReplacesTwoPreviouslyRenderedRows()
    {
        var screen = new VtScreenBuffer(80, 6);
        screen.FeedText("layer a: 10%\r\nlayer b: 10%\r\n");
        screen.FeedText("\u001b[2A\u001b[2Klayer a: 60%\r\n\u001b[2Klayer b: 40%\r\n");
        screen.FeedText("\u001b[2A\u001b[2Klayer a: done\r\n\u001b[2Klayer b: done\r\n");
        Assert.Equal("layer a: done\nlayer b: done", Text(screen));
    }

    [Theory] // :117–124
    [InlineData("#8")]
    [InlineData("#6")]
    [InlineData("%G")]
    [InlineData(" F")]
    [InlineData("-A")]
    [InlineData(".A")]
    [InlineData("(%5")]
    [InlineData("(B")]
    public void UnknownEscapeIntermediateFinalByteNeverBecomesText(string intermediate) =>
        EachCut("a\u001b" + intermediate + "b", screen => Assert.Equal("ab", Text(screen)));

    [Fact] // :125–133 uses native, column-preserving LF
    public void InterruptedEscapeProcessesTheReplacementSgrOrNativeLineFeed()
    {
        EachCut("a\u001b#\u001b[31mb", screen =>
        {
            Assert.Equal("ab", Text(screen));
            Assert.Equal(0x01000001u, screen.GetSnapshot(0).Lines[0][1].Fg);
        });
        EachCut("a\u001b#\n8b", screen => Assert.Equal("a\n 8b", Text(screen)));
    }

    private static void EachCut(string text, Action<VtScreenBuffer> check)
    {
        var input = Encoding.UTF8.GetBytes(text);
        for (var cut = 0; cut <= input.Length; cut++)
        {
            var screen = new VtScreenBuffer(80, 6);
            screen.Feed(input.AsSpan(0, cut));
            screen.Feed(input.AsSpan(cut));
            check(screen);
        }
    }

    private static string Text(VtScreenBuffer screen)
    {
        var view = screen.GetSnapshot(0);
        return screen.ExtractText(0, 0, view.Rows - 1, view.Columns - 1, 0).TrimEnd('\n');
    }
}
