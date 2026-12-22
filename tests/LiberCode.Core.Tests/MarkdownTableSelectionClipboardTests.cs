using System.Xml.Linq;
using LiberCode.Core.Orchestration;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class MarkdownTableSelectionClipboardTests
{
    [Fact]
    public void OnlyExactChosenCellsAndTheirAlignmentAreSerialized()
    {
        var copy = MarkdownTableSelectionClipboard.SerializeRow(["Alice", "Engineer"], ["---", ":---:"]);
        Assert.True(copy.HasValue);
        Assert.Equal("| Alice | Engineer |\n| --- | :---: |", copy.Value.Text);
        var table = XElement.Parse(copy.Value.Html);
        var cells = table.Descendants("td").ToArray();
        Assert.Equal(new[] { "Alice", "Engineer" }, cells.Select(cell => cell.Value));
        Assert.Equal("center", (string?)cells[1].Attribute("align"));
        Assert.Empty(table.Descendants("th"));
    }

    [Fact]
    public void TheSupportedLiteralDelimitersAndMarkersAreEscapedAndHeadersStayHeaders()
    {
        var copy = MarkdownTableSelectionClipboard.SerializeRow(["A | B *", "code_"], ["---", "---:"], isHeader: true);
        Assert.True(copy.HasValue);
        Assert.Contains(@"A \| B \*", copy.Value.Text);
        Assert.Contains(@"code\_", copy.Value.Text);
        Assert.Contains(" | ---: |", copy.Value.Text);
        var table = XElement.Parse(copy.Value.Html);
        Assert.Equal(new[] { "A | B *", "code_" }, table.Descendants("th").Select(cell => cell.Value));
        Assert.Empty(table.Descendants("td"));
    }

    [Fact]
    public void OneCellAndOverBudgetSelectionFallBackRatherThanFakingARichTable()
    {
        Assert.Null(MarkdownTableSelectionClipboard.SerializeRow(["one"], ["---"]));
        foreach (var complex in new[] { "&copy;", "<tag>", "[link]", "`tick", "C:\\a.txt", "$x$", "A  B", "A\u00A0B", " A", "" })
            Assert.Null(MarkdownTableSelectionClipboard.SerializeRow([complex, "two"], []));
        Assert.Null(MarkdownTableSelectionClipboard.SerializeRow([new string('x', 32 * 1024), "extra"], []));
        Assert.Null(MarkdownTableSelectionClipboard.SerializeRow(Enumerable.Repeat("a", 65).ToArray(), []));
    }
}
