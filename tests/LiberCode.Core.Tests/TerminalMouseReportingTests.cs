using LiberCode.Core.Terminal;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class TerminalMouseReportingTests
{
    [Fact]
    public void DropsRepeatedSgrMotionUntilAnotherRealMouseActionResetsTheCell()
    {
        var buffer = new VtScreenBuffer(120, 10);
        byte[]? Motion() => buffer.EncodeMouseReport(TerminalMouseAction.Motion, TerminalMouseButton.None, 3, 7);
        Assert.Null(Motion());
        buffer.FeedText("\u001b[?1003;1006h");

        byte[] motion = "\u001b[<35;8;4M"u8.ToArray();
        Assert.Equal(motion, Motion());
        Assert.Null(Motion());
        Assert.Equal("\u001b[<0;8;4M"u8.ToArray(),
            buffer.EncodeMouseReport(TerminalMouseAction.Press, TerminalMouseButton.Left, 3, 7));
        Assert.Equal(motion, Motion());
        Assert.Null(Motion());
        Assert.Equal("\u001b[<0;8;4m"u8.ToArray(),
            buffer.EncodeMouseReport(TerminalMouseAction.Release, TerminalMouseButton.Left, 3, 7));
        Assert.Equal(motion, Motion());

        Assert.Null(buffer.EncodeMouseReport(TerminalMouseAction.Motion, TerminalMouseButton.None, -1, 7));
        Assert.Null(buffer.EncodeMouseReport(TerminalMouseAction.Motion, TerminalMouseButton.None, 10, 7));
        Assert.Null(buffer.EncodeMouseReport(TerminalMouseAction.Motion, TerminalMouseButton.None, 3, 120));
        Assert.Null(Motion());
        buffer.ResetMouseReportHistory();
        Assert.Equal(motion, Motion());
        buffer.FeedText("\u001b[?1003l");
        Assert.Null(Motion());
    }

    [Fact]
    public void EmitsRawLegacyAndExplicitUtf8AsDistinctMotionReports()
    {
        var buffer = new VtScreenBuffer(260, 10);
        byte[]? Motion(int column = 95, TerminalMouseButton button = TerminalMouseButton.Left) =>
            buffer.EncodeMouseReport(TerminalMouseAction.Motion, button, 3, column);
        byte[] legacy = [27, 91, 77, 64, 128, 36];
        byte[] utf8 = [27, 91, 77, 64, 194, 128, 36];

        buffer.FeedText("\u001b[?1000h");
        Assert.Null(Motion());
        buffer.FeedText("\u001b[?1002h");
        Assert.Null(Motion(button: TerminalMouseButton.None));
        Assert.Equal(legacy, Motion());
        Assert.Null(Motion());
        Assert.Null(Motion(column: 223)); // Legacy x+32 cannot fit one byte.

        buffer.FeedText("\u001b[?1005h");
        Assert.Equal(utf8, Motion());
        Assert.Null(Motion());
        buffer.FeedText("\u001b[?1005l");
        Assert.Equal(legacy, Motion());
        Assert.Null(Motion());
        buffer.FeedText("\u001bc"); // RIS cancels tracking, encoding and recorded motion.
        Assert.Null(Motion());
        buffer.FeedText("\u001b[?1002h");
        Assert.Equal(legacy, Motion());
    }
}
