using LiberCode.Core.Terminal;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class TerminalWindowsNodeEsmLexicalTests
{
    [Fact]
    public void FrozenEncodedDriveFrameRetainsExactLexicalAndTerminalCellSpans()
    {
        // Frozen terminal-links.test.ts:96, fourth vector. No file, process or URI action.
        const string prefix = "    at main (";
        const string printed = "file:///c%3A/my%20app/boom.mjs:10:15";
        const string row = prefix + printed + ")";
        const int columns = 88;
        var vt = new VtScreenBuffer(columns, 3);
        vt.FeedText(row);
        var screen = vt.GetSourceLocationSnapshot(0);
        Assert.Equal(row, vt.ExtractText(0, 0, 0, row.Length - 1, 0));
        var end = prefix.Length + printed.Length;

        for (var cell = 0; cell < columns; cell++)
        {
            Assert.Null(TerminalCompilerLink.At(row, cell, windows: false));
            Assert.Null(TerminalCompilerLink.AtCell(screen, (0, cell), windows: false));
            Check(TerminalCompilerLink.At(row, cell, windows: true), cell);
            Check(TerminalCompilerLink.AtCell(screen, (0, cell), windows: true), cell);
        }

        void Check(TerminalCompilerLink? hit, int cell)
        {
            if (cell < prefix.Length || cell >= end)
            {
                Assert.Null(hit);
                return;
            }
            Assert.NotNull(hit);
            Assert.True(hit.IsNodeEsmFrame);
            Assert.Equal("c:/my app/boom.mjs", hit.Path);
            Assert.Equal(10, hit.Line);
            Assert.Equal(15, hit.Column);
            Assert.Equal(prefix.Length, hit.Start);
            Assert.Equal(end, hit.End);
        }
    }

    [Theory]
    [InlineData("file://fixture-host/c%3A/my%20app/boom.mjs:10:15")]
    [InlineData("file:///my%20app/boom.mjs:10:15")]
    [InlineData("file:///c%3A/my%21app/boom.mjs:10:15")]
    [InlineData("file:///c%3A/my%20app//boom.mjs:10:15")]
    [InlineData("file:///c%3A/my%20app%20/boom.mjs:10:15")]
    [InlineData("file:///c%3A/my%20app/boom.mjs:0:15")]
    [InlineData("file:///c%3A/my%20app/boom.mjs:10:0")]
    [InlineData("file:///c%3A/my%20app/boom.mjs:10")]
    public void MissingDriveOrIncompleteFrameNeverRetargetsInnerText(string printed)
    {
        var row = "    at main (" + printed + ")";
        Assert.All(Enumerable.Range(0, row.Length), cell => Assert.Null(TerminalCompilerLink.At(row, cell, windows: true)));
    }

    [Fact]
    public void ACompleteLookingVisualContinuationIsNotASeparateFrame()
    {
        const string row = "    at main (file:///c%3A/my%20app/boom.mjs:10:15)";
        const int columns = 88;
        var vt = new VtScreenBuffer(columns, 3);
        vt.FeedText(new string('x', columns) + row);
        var screen = vt.GetSourceLocationSnapshot(0);
        Assert.True(TerminalLogicalLink.IsSoftWrapped(screen, 1));
        Assert.All(Enumerable.Range(0, columns), cell =>
            Assert.Null(TerminalCompilerLink.AtCell(screen, (1, cell), windows: true)));
    }
}
