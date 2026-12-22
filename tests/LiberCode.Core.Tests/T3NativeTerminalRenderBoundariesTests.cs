using System.Text;
using LiberCode.Core.Terminal;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3NativeTerminalRenderBoundariesTests
{
    [Fact]
    public void DirectForegroundAndBackgroundResetIndependently()
    {
        var buffer = new VtScreenBuffer(cols: 32, rows: 10);
        buffer.FeedText("\u001b[38;2;123;45;67mF\u001b[39;48;2;9;8;7mB\u001b[0mD" +
            "\u001b[38;2;12;34;56;48;2;78;90;123mC\u001b[0mE");
        Assert.Equal(new[]
        {
            ('F', 0x027b2d43u, 0u), ('B', 0u, 0x02090807u), ('D', 0u, 0u),
            ('C', 0x020c2238u, 0x024e5a7bu), ('E', 0u, 0u), (' ', 0u, 0u)
        }, buffer.GetSnapshot(0).Lines[0].Take(6).Select(cell => (cell.Char, cell.Fg, cell.Bg)));
    }

    [Fact]
    public void FragmentingUtf8AndCsiAtEveryBytePreservesNativeCells()
    {
        var bytes = Encoding.UTF8.GetBytes("plain\r\n\u001b[1;31m界色\u001b[0m tail");
        var direct = new VtScreenBuffer(cols: 32, rows: 10);
        direct.Feed(bytes);
        var fragmented = new VtScreenBuffer(cols: 32, rows: 10);
        for (var index = 0; index < bytes.Length; index++)
            fragmented.Feed(bytes.AsSpan(index, 1));

        var directGrid = direct.GetSnapshot(0);
        var result = fragmented.GetSnapshot(0);
        Assert.Equal((directGrid.Columns, directGrid.Rows, directGrid.CursorCol, directGrid.CursorRow),
            (result.Columns, result.Rows, result.CursorCol, result.CursorRow));
        Assert.Equal(directGrid.Lines.SelectMany(line => line), result.Lines.SelectMany(line => line));
        Assert.Equal('界', result.Lines[1][0].Char);
        Assert.True(result.Lines[1][1].Flags.HasFlag(TerminalCellFlags.WideContinuation));
        Assert.True(result.Lines[1][0].Flags.HasFlag(TerminalCellFlags.Bold));
        Assert.Equal(0x01000001u, result.Lines[1][0].Fg);
    }

    [Fact]
    public void RetainsOverOneThousandSyntheticHistoryRows()
    {
        var buffer = new VtScreenBuffer(cols: 80, rows: 10);
        buffer.FeedText(string.Concat(Enumerable.Range(0, 1200)
            .Select(value => value.ToString(System.Globalization.CultureInfo.InvariantCulture) + "\r\n")));
        var latest = buffer.GetSnapshot(0);
        Assert.True(latest.ScrollbackCount > 1000);
        Assert.Equal('0', buffer.GetSnapshot(latest.ScrollbackCount).Lines[0][0].Char);
        Assert.NotEqual('0', latest.Lines[0][0].Char);
    }
    [Fact]
    public void CombiningMarksPreserveStyledCellBoundariesAcrossChunks()
    {
        var buffer = new VtScreenBuffer(cols: 32, rows: 10);
        buffer.FeedText("\u001b[1;3;4;38;2;123;45;67;48;2;9;8;7me");
        var chunk = Encoding.UTF8.GetBytes(new string('\u0301', 64));
        foreach (var value in chunk)
            buffer.Feed([value]);
        buffer.FeedText("\u001b[0m界");
        var frame = buffer.GetSnapshot(0);
        Assert.Equal(3, frame.CursorCol);
        Assert.Equal(new string('\u0301', 64), frame.Lines[0][0].CombiningSuffix);
        Assert.Equal((0x027b2d43u, 0x02090807u), (frame.Lines[0][0].Fg, frame.Lines[0][0].Bg));
        Assert.True(frame.Lines[0][0].Flags.HasFlag(TerminalCellFlags.Bold | TerminalCellFlags.Italic | TerminalCellFlags.Underline));
        Assert.Equal('界', frame.Lines[0][1].Char);
        Assert.True(frame.Lines[0][2].Flags.HasFlag(TerminalCellFlags.WideContinuation));
        Assert.Equal("e" + new string('\u0301', 64), VtScreenBuffer.CaptureTextInSnapshot(frame, 0, 0, 0, 0, 0).Text);
    }

    [Fact]
    public void CombiningDoesNotTriggerWrapOrInheritThePriorLineAfterControl()
    {
        var buffer = new VtScreenBuffer(cols: 20, rows: 5);
        buffer.FeedText(new string('x', 19) + "e");
        buffer.FeedText("\u0301");
        var before = buffer.GetSnapshot(0);
        Assert.Equal(0, before.CursorRow);
        Assert.Equal("\u0301", before.Lines[0][19].CombiningSuffix);
        buffer.FeedText("y\r\n\u0301");
        var after = buffer.GetSnapshot(0);
        Assert.Equal('y', after.Lines[1][0].Char);
        Assert.Null(after.Lines[1][0].CombiningSuffix);
        Assert.Equal("\u0301", after.Lines[0][19].CombiningSuffix);
        buffer.ClearAll();
        buffer.FeedText("\u0301");
        Assert.Null(buffer.GetSnapshot(0).Lines[0][0].CombiningSuffix);
    }

    [Fact]
    public void DecoratedTextNeverPublishesAnUndecoratedLinkOrPrintedPath()
    {
        static TerminalRenderSnapshot Snapshot(string value)
        {
            var buffer = new VtScreenBuffer(cols: 80, rows: 6);
            buffer.FeedText(value);
            return buffer.GetSnapshot(0);
        }
        Assert.NotNull(TerminalCompilerLink.AtCell(Snapshot("src/a.ts:2:3"), (0, 2)));
        Assert.Null(TerminalCompilerLink.AtCell(Snapshot("s\u0301rc/a.ts:2:3"), (0, 2)));
        Assert.NotNull(TerminalPrintedPath.AtCell(Snapshot("~/src/a.ts"), (0, 3)));
        Assert.Null(TerminalPrintedPath.AtCell(Snapshot("~/s\u0301rc/a.ts"), (0, 3)));
        Assert.NotNull(TerminalPrintedWebLink.AtCell(Snapshot("https://example.invalid/a"), (0, 8)));
        Assert.Null(TerminalPrintedWebLink.AtCell(Snapshot("https://e\u0301xample.invalid/a"), (0, 8)));
    }

}
