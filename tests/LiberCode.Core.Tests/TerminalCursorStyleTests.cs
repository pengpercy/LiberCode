using LiberCode.Core.Terminal;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class TerminalCursorStyleTests
{
    [Theory]
    [InlineData("1", true, true)]
    [InlineData("2", true, false)]
    [InlineData("5", false, true)]
    [InlineData("6", false, false)]
    public void CompleteStyleIsAtomicAndIndependentOfVisibility(string parameter, bool block, bool blinking)
    {
        var buffer = new VtScreenBuffer();
        var replies = 0;
        buffer.ResponseRequested += _ => replies++;
        buffer.FeedText("\u001b[2;3H\u001b[" + parameter + " ");
        var pending = buffer.GetSnapshot(0);
        buffer.FeedText("q");
        var styled = buffer.GetSnapshot(0);
        Assert.Equal((false, false), (pending.CursorBlock, pending.CursorBlinking));
        Assert.Equal((block, blinking), (styled.CursorBlock, styled.CursorBlinking));
        Assert.Equal((2, 1, true), (styled.CursorCol, styled.CursorRow, styled.CursorVisible));
        Assert.Equal(TerminalCell.Empty, styled.Lines[1][2]);
        buffer.FeedText("\u001b[?25l");
        Assert.False(buffer.GetSnapshot(0).CursorVisible);
        buffer.FeedText("\u001b[?25h");
        var restored = buffer.GetSnapshot(0);
        Assert.Equal((true, block, blinking), (restored.CursorVisible, restored.CursorBlock, restored.CursorBlinking));
        Assert.Equal(0, replies);
    }

    [Fact]
    public void UnrelatedOrMalformedRequestsDoNotChangeTheExplicitShape()
    {
        var buffer = new VtScreenBuffer();
        buffer.FeedText("\u001b[1 q");
        foreach (var invalid in new[] { "5q", "?6 q", "2;5 q", "6  q", "!q", "9 q", new string('0', 300) + "5 q" })
        {
            buffer.FeedText("\u001b[" + invalid);
            var state = buffer.GetSnapshot(0);
            Assert.True(state.CursorBlock && state.CursorBlinking);
            Assert.Equal(0, state.CursorCol);
        }
    }

    [Theory]
    [InlineData("\u001b[0 q")]
    [InlineData("\u001b[ q")]
    [InlineData("\u001bc")]
    public void ResetRestoresNativeSteadyBarWithoutChangingEarlierSnapshot(string reset)
    {
        var buffer = new VtScreenBuffer();
        buffer.FeedText("\u001b[1 q");
        var prior = buffer.GetSnapshot(0);
        buffer.FeedText(reset);
        var current = buffer.GetSnapshot(0);
        Assert.True(prior.CursorBlock && prior.CursorBlinking);
        Assert.False(current.CursorBlock || current.CursorBlinking);
    }
}
