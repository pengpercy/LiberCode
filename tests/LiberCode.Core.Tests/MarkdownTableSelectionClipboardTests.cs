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
    public void CompleteFrozenTableExportsAllRowsWithOriginalColumnAlignment()
    {
        var copy = MarkdownTableSelectionClipboard.SerializeCompleteTable(
            [["Name", "Role", "Score"], ["Alice", "Engineer", "10"], ["Bob", "Designer", "20"]],
            ["---", ":---:", "---:"]);
        Assert.True(copy.HasValue);
        Assert.Equal("| Name | Role | Score |\n| --- | :---: | ---: |\n| Alice | Engineer | 10 |\n| Bob | Designer | 20 |", copy.Value.Text);
        var table = XElement.Parse(copy.Value.Html);
        var header = Assert.Single(table.Element("thead")!.Elements("tr"));
        var body = table.Element("tbody")!.Elements("tr").ToArray();
        Assert.Equal(new[] { "Name", "Role", "Score" }, header.Elements("th").Select(cell => cell.Value));
        Assert.Equal(2, body.Length);
        Assert.Equal(new[] { "Alice", "Engineer", "10", "Bob", "Designer", "20" },
            body.SelectMany(row => row.Elements("td")).Select(cell => cell.Value));
        Assert.All(new[] { header }.Concat(body), row =>
            Assert.Equal(new[] { "left", "center", "right" }, row.Elements().Select(cell => (string?)cell.Attribute("align"))));
    }

    [Fact]
    public void WrappedDataRowsAllowOnlyLeadingPlaceholdersAndKeepBothRowsInTheHtmlBody()
    {
        var copy = MarkdownTableSelectionClipboard.SerializeWrappedDataRows(
            [["", "Engineer", "10"], ["Bob", "Designer", "20"]], ["---", ":---:", "---:"]);
        Assert.True(copy.HasValue);
        Assert.Equal("|  | Engineer | 10 |\n| --- | :---: | ---: |\n| Bob | Designer | 20 |", copy.Value.Text);
        var table = XElement.Parse(copy.Value.Html);
        Assert.Null(table.Element("thead"));
        var rows = table.Element("tbody")!.Elements("tr").ToArray();
        Assert.Equal(2, rows.Length);
        Assert.Equal(new[] { "", "Engineer", "10", "Bob", "Designer", "20" },
            rows.SelectMany(row => row.Elements("td")).Select(cell => cell.Value));
        Assert.All(rows, row => Assert.Equal(new[] { "left", "center", "right" },
            row.Elements().Select(cell => (string?)cell.Attribute("align"))));
        Assert.Null(MarkdownTableSelectionClipboard.SerializeWrappedDataRows([["", "b", ""], ["c", "d", "e"]], []));
        Assert.Null(MarkdownTableSelectionClipboard.SerializeWrappedDataRows([["", "b", "c"], ["d", "", "e"]], []));
    }

    [Fact]
    public void FullTableRejectsRaggedOrComplexRowsAndCapsTotalCellsAndText()
    {
        Assert.Null(MarkdownTableSelectionClipboard.SerializeCompleteTable([["a", "b"], ["c"]], []));
        Assert.Null(MarkdownTableSelectionClipboard.SerializeCompleteTable([["a", "b"], ["c", ""]], []));
        Assert.Null(MarkdownTableSelectionClipboard.SerializeCompleteTable([["a", "b"], ["c", "$x$"]], []));
        Assert.Null(MarkdownTableSelectionClipboard.SerializeCompleteTable(
            Enumerable.Range(0, 33).Select(_ => (IReadOnlyList<string>)new[] { "left", "right" }).ToArray(), []));
        var eightKi = new string('x', 8192);
        Assert.Null(MarkdownTableSelectionClipboard.SerializeCompleteTable(
            [[eightKi, eightKi], [eightKi, eightKi + "x"]], []));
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
