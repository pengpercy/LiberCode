using LiberCode.Core.Terminal;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class TerminalMixedLinkTests
{
    private const string Quoted = @"C:\Jane Doe\index.ts:12";
    private const string Url = "https://example.com/docs";
    private const string Relative = "src/index.ts";
    private const string Row = "\"" + Quoted + "\" " + Url + " " + Relative;

    [Fact]
    public void FrozenWindowsMixedRowHasTwoDistinctFileRegionsAndAnInertUrl()
    {
        var buffer = new VtScreenBuffer(cols: 96, rows: 3);
        buffer.FeedText(Row);
        var screen = buffer.GetSnapshot(0);
        for (var i = 0; i < screen.Columns; i++)
        {
            var hit = TerminalCompilerLink.AtCell(screen, (0, i), windows: true);
            Assert.Equal(TerminalCompilerLink.At(Row, i, windows: true), hit);
            if (i >= 1 && i < 1 + Quoted.Length)
            {
                Assert.NotNull(hit);
                Assert.Equal(@"C:\Jane Doe\index.ts", hit.Path);
                Assert.Equal(12, hit.Line);
                Assert.Null(hit.Column);
                Assert.Equal((1, 1 + Quoted.Length), (hit.Start, hit.End));
            }
            else if (i >= Row.Length - Relative.Length && i < Row.Length)
            {
                Assert.NotNull(hit);
                Assert.Equal(Relative, hit.Path);
                Assert.Null((int?)hit.Line);
                Assert.Null(hit.Column);
                Assert.Equal((Row.Length - Relative.Length, Row.Length), (hit.Start, hit.End));
            }
            else Assert.Null(hit);
        }
    }

    [Theory]
    [InlineData("\"Jane Doe/index.ts:12\" https://example.com/src/(src/local.ts:6) src/index.ts")]
    [InlineData("\"Jane Doe/index.ts:12\" https://example.com/docs?a=src/index.ts src/index.ts")]
    [InlineData("\"Jane Doe/index.ts:12\" http://example.org/something https://example.com/docs src/index.ts")]
    public void BareFileAfterTheUrlDoesNotInheritAQuotedPositionOrAnInnerUrlPath(string text)
    {
        var start = text.IndexOf("https://", StringComparison.Ordinal);
        var end = text.IndexOf(' ', start);
        for (var i = start; i < end; ++i)
            Assert.Null(TerminalCompilerLink.At(text, i, windows: false));
        var last = TerminalCompilerLink.At(text, text.Length - 1, windows: false);
        Assert.NotNull(last);
        Assert.Equal(Relative, last.Path);
        Assert.Null((int?)last.Line);
    }

    [Theory]
    [InlineData("\"Jane Doe/index.ts:12\" file:///etc/passwd src/index.ts")]
    [InlineData("\"Jane Doe/index.ts:12\" https://example.com/docs ../outside.go")]
    [InlineData("\"Jane Doe/index.ts:12\" https://example.com/docs src/../index.ts")]
    [InlineData("\"Jane Doe/index.ts:12\" https://example.com/docs src/CON.ts")]
    [InlineData("\"Jane Doe/index.ts:12\" https://example.com/docs /src/index.ts")]
    [InlineData("\"Jane Doe/index.ts:12\" https://example.com/docs src//index.ts")]
    [InlineData("\"Jane Doe/index.ts:12\" https://example.com/docs src/index.ts:4")]
    [InlineData("\"Jane Doe/index.ts:0\" https://example.com/docs src/index.ts")]
    [InlineData("\"../Jane Doe/index.ts:3\" https://example.com/docs src/index.ts")]
    [InlineData("\"Jane Doe/index.ts:12 https://example.com/docs src/index.ts")]
    [InlineData("\"Jane Doe/index.ts:12\"https://example.com/docs src/index.ts")]
    [InlineData("\"Jane Doe/index.ts:12\" src/index.ts")]
    [InlineData("\"Jane Doe/index.ts:12\" https://example.com/docs src/index.ts src/other.ts")]
    [InlineData("\"Jane Doe/index.ts:12\" https://example.com/docs README.md")]
    [InlineData("https://example.com/docs src/index.ts")]
    public void MalformedListsNeverRestartAtAnInnerWord(string text)
    {
        for (var i = 0; i < text.Length; i++)
        {
            Assert.Null(TerminalCompilerLink.At(text, i, windows: true));
            Assert.Null(TerminalCompilerLink.At(text, i, windows: false));
        }
    }

    [Fact]
    public void PhysicalWrapCannotPromoteOnlyTheQuotedOrBareSuffix()
    {
        var local = Row.Replace(@"C:\Jane Doe\", "Jane Doe/", StringComparison.Ordinal);
        var width = local.Length;
        var buffer = new VtScreenBuffer(cols: width, rows: 4);
        buffer.FeedText(local + "extra\r\n");
        var edge = buffer.GetSnapshot(0);
        var second = new VtScreenBuffer(cols: width + 8, rows: 3);
        second.FeedText("/" + new string('x', width + 6) + "/" + local);
        var continuation = second.GetSnapshot(0);
        for (var i = 0; i < width; ++i)
        {
            Assert.Null(TerminalCompilerLink.AtCell(edge, (0, i), windows: false));
            Assert.Null(TerminalCompilerLink.AtCell(continuation, (1, i), windows: false));
        }
    }

    [Fact]
    public void WideGlyphPrewrapInvalidatesBothEntriesButNotAnOrdinaryNextLine()
    {
        var local = Row.Replace(@"C:\Jane Doe\", "Jane Doe/", StringComparison.Ordinal);
        var buffer = new VtScreenBuffer(cols: local.Length + 1, rows: 5);
        buffer.FeedText(local + "中\r\n" + local + "\r\nnext");
        var screen = buffer.GetSnapshot(0);
        Assert.Equal(' ', screen.Lines[0][^1].Char);
        Assert.Equal('中', screen.Lines[1][0].Char);
        Assert.True(screen.Lines[1][1].Flags.HasFlag(TerminalCellFlags.WideContinuation));
        Assert.Equal('n', screen.Lines[3][0].Char);
        var clipped = screen with { Rows = 1, Lines = [screen.Lines[0]] };
        foreach (var i in new[] { local.IndexOf(' '), local.Length - 1 })
        {
            Assert.Null(TerminalCompilerLink.AtCell(screen, (0, i), windows: false));
            Assert.Null(TerminalCompilerLink.AtCell(clipped, (0, i), windows: false));
            Assert.NotNull(TerminalCompilerLink.AtCell(screen, (2, i), windows: false));
        }
    }
}
