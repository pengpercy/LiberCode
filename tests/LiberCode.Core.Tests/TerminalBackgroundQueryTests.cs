using System.Text;
using LiberCode.Core.Terminal;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class TerminalBackgroundQueryTests
{
    [Fact]
    public void SplitBelAndStQueriesAnswerOnceUsingTheCurrentPaintColor()
    {
        var buffer = new VtScreenBuffer(40, 8);
        var replies = new List<string>();
        var titles = new List<string>();
        buffer.ResponseRequested += frame => replies.Add(Encoding.UTF8.GetString(frame));
        buffer.TitleChanged += titles.Add;
        buffer.FeedText("\u001b]2;Fixture title\a");
        buffer.FeedText("Visible cells");
        var before = buffer.GetSnapshot(0);

        buffer.FeedText("\u001b]");
        buffer.FeedText("11;");
        buffer.FeedText("?");
        Assert.Empty(replies);
        buffer.FeedText("\a");
        Assert.Equal("\u001b]11;rgb:fcfc/fcfc/fcfc\u001b\\", Assert.Single(replies));

        buffer.SetReportedBackground(0x17, 0x17, 0x19);
        Assert.Single(replies); // Publishing a theme is not terminal input.
        buffer.FeedText("\u001b]11;?");
        buffer.FeedText("\u001b");
        Assert.Single(replies);
        buffer.FeedText("\\");
        Assert.Equal<string>([
            "\u001b]11;rgb:fcfc/fcfc/fcfc\u001b\\",
            "\u001b]11;rgb:1717/1717/1919\u001b\\",
        ], replies);

        buffer.SetReportedBackground(0x01, 0xA4, 0xFF);
        buffer.FeedText("\u001b]11;?\u001b\\");
        Assert.Equal(3, replies.Count);
        Assert.Equal("\u001b]11;rgb:0101/a4a4/ffff\u001b\\", replies[2]);
        Assert.Equal("Fixture title", buffer.Title);
        Assert.Equal("Fixture title", Assert.Single(titles));
        AssertSameDisplay(before, buffer.GetSnapshot(0));
    }

    [Fact]
    public void OrdinaryNonQueriesStaySilentAndNeverChangeTheReportedColorOrDisplay()
    {
        var buffer = new VtScreenBuffer(40, 8);
        buffer.SetReportedBackground(0x17, 0x17, 0x19);
        var replies = new List<string>();
        var titles = new List<string>();
        buffer.ResponseRequested += frame => replies.Add(Encoding.UTF8.GetString(frame));
        buffer.TitleChanged += titles.Add;
        buffer.FeedText("\u001b]0;Original title\u001b\\ok");
        var before = buffer.GetSnapshot(0);

        buffer.FeedText("\u001b]11;rgb:ffff/ffff/ffff\a"); // Setting colors is not supported.
        buffer.FeedText("\u001b]10;?\a"); // A neighboring OSC number is not this query.
        buffer.FeedText("\u001b]11;? \u001b\\"); // Exact query payload is required.
        Assert.Empty(replies);

        buffer.FeedText("\u001b[6n\u001b]11;?\a");
        Assert.Equal<string>(["\u001b[1;3R", "\u001b]11;rgb:1717/1717/1919\u001b\\"], replies);
        Assert.Equal("Original title", buffer.Title);
        Assert.Equal("Original title", Assert.Single(titles));
        AssertSameDisplay(before, buffer.GetSnapshot(0));
    }

    private static void AssertSameDisplay(TerminalRenderSnapshot before, TerminalRenderSnapshot after)
    {
        Assert.Equal((before.Columns, before.Rows, before.CursorCol, before.CursorRow, before.CursorVisible,
            before.ScrollbackCount, before.CursorBlock, before.CursorBlinking),
            (after.Columns, after.Rows, after.CursorCol, after.CursorRow, after.CursorVisible,
                after.ScrollbackCount, after.CursorBlock, after.CursorBlinking));
        Assert.Equal<TerminalCell>(before.Lines.SelectMany(row => row), after.Lines.SelectMany(row => row));
        Assert.Equal<TerminalRowWrap>(before.RowWraps, after.RowWraps);
    }
}
