using LiberCode.Core.Terminal;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3TerminalLocalClickSelectionTests
{
    private static TerminalCell[] Row(string text) =>
        text.Select(ch => new TerminalCell(ch, 0, 0, TerminalCellFlags.None)).ToArray();

    [Fact]
    public void OnlyMultiClicksSelectWordOrVisibleRow()
    {
        var row = Row("  word_two; next   ");
        Assert.Null(TerminalClickSelection.Resolve(row, 5, 1));
        Assert.Equal((2, 9), TerminalClickSelection.Resolve(row, 5, 2)!.Value);
        Assert.Equal((10, 10), TerminalClickSelection.Resolve(row, 10, 2)!.Value);
        Assert.Equal((0, row.Length - 1), TerminalClickSelection.Resolve(row, 5, 3)!.Value);
        Assert.Null(TerminalClickSelection.Resolve(row, row.Length, 3));
    }

    [Fact]
    public void ClickingTheContinuationCellKeepsTheWholeWideCharacter()
    {
        var row = Row(" 文 ");
        row[2] = row[2] with { Flags = TerminalCellFlags.WideContinuation };
        Assert.Equal((1, 2), TerminalClickSelection.Resolve(row, 2, 2)!.Value);
    }
}
