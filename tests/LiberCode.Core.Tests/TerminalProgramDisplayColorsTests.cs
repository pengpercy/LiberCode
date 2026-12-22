using System.Text;
using LiberCode.Core.Terminal;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class TerminalProgramDisplayColorsTests
{
    [Fact]
    public void DisplayOverridesAreAtomicAndLeaveExistingCellsAndWireResponsesUntouched()
    {
        var buffer = new VtScreenBuffer(40, 8);
        var replies = new List<byte[]>();
        buffer.ResponseRequested += replies.Add;
        buffer.SetReportedBackground(9, 10, 11);
        buffer.FeedText("\u001b[?25l\u001b[7mI\u001b[0mD\u001b[48;2;9;8;7mB\u001b[0m");
        var before = buffer.GetSnapshot(0);
        Assert.Equal("IDB", new string(before.Lines[0].Take(3).Select(cell => cell.Char).ToArray()));
        Assert.Equal(((uint?)null, (uint?)null), Overrides(before));

        buffer.FeedText("\u001b]10;rgb:11/22/33\a\u001b]11;rgb:44/55/66\a");
        var after = buffer.GetSnapshot(0);
        Assert.Equal(((uint?)0x112233, (uint?)0x445566), Overrides(after));
        Assert.Equal(before.Lines.SelectMany(row => row), after.Lines.SelectMany(row => row));
        Assert.Equal((before.CursorCol, before.CursorRow, before.CursorVisible), (after.CursorCol, after.CursorRow, after.CursorVisible));
        Assert.Empty(replies);
        buffer.FeedText("\u001b]11;?\a"); // The existing exact query still reports the configured theme.
        Assert.Equal("\u001b]11;rgb:0909/0a0a/0b0b\u001b\\", Encoding.ASCII.GetString(Assert.Single(replies)));
    }

    [Fact]
    public void ValidBlackFramesRemainPerBufferAndStrictResetsDoNotCrossFields()
    {
        var first = new VtScreenBuffer(20, 4);
        var peer = new VtScreenBuffer(20, 4);
        var replies = 0;
        first.ResponseRequested += _ => replies++;
        first.FeedText("\u001b]10;rgb:00/00/00\u001b");
        Assert.Equal(((uint?)null, (uint?)null), Overrides(first.GetSnapshot(0)));
        first.FeedText("\\");
        first.FeedText("\u001b]11;rgb:AA/bb/0C\a");
        Assert.Equal(((uint?)0, (uint?)0xAABB0C), Overrides(first.GetSnapshot(0)));
        Assert.Equal(((uint?)null, (uint?)null), Overrides(peer.GetSnapshot(0)));

        first.FeedText("\u001b]10;rgb: 1/22/33\a\u001b]11;rgb:44/55/66;x\a\u001b]11;rgb:GG/44/66\a");
        Assert.Equal(((uint?)0, (uint?)0xAABB0C), Overrides(first.GetSnapshot(0)));
        first.FeedText("\u001b]110\u001b\\");
        Assert.Equal(((uint?)null, (uint?)0xAABB0C), Overrides(first.GetSnapshot(0)));
        first.FeedText("\u001b]111\a");
        Assert.Equal(((uint?)null, (uint?)null), Overrides(first.GetSnapshot(0)));
        Assert.Equal(0, replies);
    }

    // Reflection keeps this fixture executable against the old public snapshot.
    private static (uint?, uint?) Overrides(TerminalRenderSnapshot snapshot)
    {
        uint? Read(string name) => typeof(TerminalRenderSnapshot).GetProperty(name)?.GetValue(snapshot) is uint rgb ? rgb : null;
        return (Read("DisplayForegroundRgb"), Read("DisplayBackgroundRgb"));
    }
}
