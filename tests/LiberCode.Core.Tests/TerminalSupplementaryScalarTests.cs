using System.Text;
using LiberCode.Core.Terminal;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class TerminalSupplementaryScalarTests
{
    [Fact]
    public void ACompleteWideScalarWrapsBeforeTheFinalColumnAndIsCopiedInBothPaths()
    {
        var screen = new VtScreenBuffer(20, 5);
        var prefix = new string('a', 19);
        var encoded = Encoding.UTF8.GetBytes("🙂");
        screen.FeedText(prefix);
        screen.Feed(encoded.AsSpan(0, 2));
        Assert.Equal(19, screen.GetSnapshot(0).CursorCol);
        Assert.Equal(0, screen.GetSnapshot(0).CursorRow);
        screen.Feed(encoded.AsSpan(2));
        screen.FeedText("Z");
        var frame = screen.GetSnapshot(0);
        Assert.Equal((1, 3), (frame.CursorRow, frame.CursorCol));
        Assert.Equal(' ', frame.Lines[0][19].Char);
        Assert.True(frame.Lines[1][1].Flags.HasFlag(TerminalCellFlags.WideContinuation));
        Assert.Equal('Z', frame.Lines[1][2].Char);
        Assert.Equal(new TerminalRowWrap(false, 19), frame.RowWraps[0]);
        Assert.Equal("🙂Z", screen.CaptureText(1, 0, 1, 2, 0).Text);
        Assert.Equal(prefix + "🙂Z", screen.CaptureRetainedSelection()!.Text);
    }

    [Theory]
    [InlineData("X", "A XZ")]
    [InlineData("\u001b[1X", "A  Z")]
    [InlineData("\u001b[K", "A")]
    [InlineData("\u001b[1@", "A   Z")]
    [InlineData("\u001b[1P", "A Z")]
    public void MutatingTheContinuationNeverLeavesAnOrphan(string update, string expected)
    {
        var screen = new VtScreenBuffer(20, 5);
        screen.FeedText("A🙂Z");
        screen.FeedText("\u001b[1;3H" + update);
        Assert.Equal(expected, screen.CaptureText(0, 0, 0, 19, 0).Text);
    }

    [Fact]
    public void AOneColumnWidthReductionDoesNotKeepOnlyTheLead()
    {
        var screen = new VtScreenBuffer(21, 5);
        var prefix = new string('a', 19);
        screen.FeedText(prefix + "🙂");
        screen.Resize(20, 5);
        Assert.Equal(' ', screen.GetSnapshot(0).Lines[0][19].Char);
        Assert.Equal(prefix, screen.CaptureText(0, 0, 0, 19, 0).Text);
        Assert.Equal(prefix, screen.CaptureRetainedSelection()!.Text);
    }

    [Fact]
    public void ADeleteAcrossTwoPairsDoesNotJoinAStaleLeadToAnotherContinuation()
    {
        var screen = new VtScreenBuffer(20, 5);
        screen.FeedText("A🙂🙃Z");
        screen.FeedText("\u001b[1;3H\u001b[2P");
        Assert.Equal("A  Z", screen.CaptureText(0, 0, 0, 19, 0).Text);
        Assert.False(screen.GetSnapshot(0).Lines[0][2].Flags.HasFlag(TerminalCellFlags.WideContinuation));
    }

    [Fact]
    public void CroppingOldHistoryOnlyChangesTheViewportCopy()
    {
        var screen = new VtScreenBuffer(21, 5);
        var prefix = new string('a', 19);
        screen.FeedText(prefix + "🙂\r\n2\r\n3\r\n4\r\n5\r\n6");
        Assert.Equal(1, screen.GetSnapshot(0).ScrollbackCount);
        screen.Resize(20, 5);
        Assert.Equal(' ', screen.GetSnapshot(1).Lines[0][19].Char);
        Assert.StartsWith(prefix + "🙂\n", screen.CaptureRetainedSelection()!.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void LiteralGlyphsDoNotChangeTheAddressOfSeparateAsciiTokens()
    {
        static VtScreenBuffer Screen(string line)
        {
            var buffer = new VtScreenBuffer(80, 5);
            buffer.FeedText(line);
            return buffer;
        }

        var good = Screen("🙂  https://example.invalid/a  src/ok.ts:2:3");
        Assert.Equal("https://example.invalid/a", TerminalPrintedWebLink.AtCell(good.GetSnapshot(0), (0, 9))?.Uri.AbsoluteUri);
        var link = Assert.IsType<TerminalCompilerLink>(TerminalCompilerLink.AtCell(good.GetSourceLocationSnapshot(0), (0, 34), windows: false));
        Assert.Equal("src/ok.ts", link.Path);
        Assert.Equal(2, link.Line);
        Assert.Equal(3, link.Column);
        Assert.Null(TerminalPrintedWebLink.AtCell(good.GetSnapshot(0), (0, 0)));
        var bad = Screen("https://exam🙂ple.invalid/a  src/a🙂.ts:2:3");
        Assert.Null(TerminalPrintedWebLink.AtCell(bad.GetSnapshot(0), (0, 9)));
        Assert.Null(TerminalCompilerLink.AtCell(bad.GetSourceLocationSnapshot(0), (0, 34), windows: false));
        Assert.Null(TerminalPrintedPath.AtCell(Screen("~/s🙂rc/a.ts").GetSnapshot(0), (0, 2)));
    }

    [Fact]
    public void ControlStringsAndTrustedStatusDoNotSharePendingGlyphState()
    {
        var screen = new VtScreenBuffer(20, 5);
        string? title = null;
        screen.TitleChanged += value => title = value;
        screen.FeedText("\u001b]0;Status🙂\a");
        Assert.Equal("Status🙂", title);
        Assert.Null(screen.CaptureRetainedSelection());
        screen.Feed(Encoding.UTF8.GetBytes("🙂").AsSpan(0, 2));
        screen.FeedHostStatusLine("Ready 🙂");
        Assert.Equal("Ready 🙂", screen.CaptureRetainedSelection()!.Text);
        Assert.Equal("Status🙂", title);
    }

    [Fact]
    public void InsertingAtTheLeftDoesNotLeaveAScalarLeadAtTheClippedRightEdge()
    {
        var screen = new VtScreenBuffer(20, 5);
        var prefix = new string('a', 18);
        screen.FeedText(prefix + "🙂");
        screen.FeedText("\u001b[1;1H\u001b[1@");
        Assert.Equal(" " + prefix, screen.CaptureText(0, 0, 0, 19, 0).Text);
        Assert.False(screen.GetSnapshot(0).Lines[0][19].HasWideScalar);
    }

    [Theory]
    [InlineData(0x1F600, true)]
    [InlineData(0x1F64F, true)]
    [InlineData(0x1F5FF, false)]
    [InlineData(0x1F650, false)]
    public void OnlyTheConfiguredEmoticonsBlockUsesTheNewWideScalarPath(int codePoint, bool wideScalar)
    {
        var screen = new VtScreenBuffer(20, 5);
        screen.FeedText(new string('a', 19) + char.ConvertFromUtf32(codePoint));
        var snapshot = screen.GetSnapshot(0);
        Assert.Equal(wideScalar, snapshot.Lines[1][0].HasWideScalar);
        Assert.Equal(wideScalar, snapshot.Lines[1][1].Flags.HasFlag(TerminalCellFlags.WideContinuation));
    }
}
