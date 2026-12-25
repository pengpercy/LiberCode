using System.IO.Compression;
using System.Text;
using LiberCode.Core.Preview;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class OdsOrdinaryGridTests
{
    private const string Start = """
        <office:document-content xmlns:office="urn:oasis:names:tc:opendocument:xmlns:office:1.0"
          xmlns:table="urn:oasis:names:tc:opendocument:xmlns:table:1.0"
          xmlns:text="urn:oasis:names:tc:opendocument:xmlns:text:1.0"
          xmlns:xlink="http://www.w3.org/1999/xlink"><office:body><office:spreadsheet>
        """;
    private const string End = "</office:spreadsheet></office:body></office:document-content>";
    private const string VisibleCell = "<table:table-cell><text:p>Visible</text:p></table:table-cell>";
    private const string VisibleRow = "<table:table-row>" + VisibleCell + "</table:table-row>";

    [Fact]
    public void CompleteOrdinaryWorksheetsReuseCachedRowsAndExposeExactNamesAndCellNavigation()
    {
        using var archive = Package(
            Sheet("Budget &amp; design",
                "<table:table-column/><table:table-column/><table:table-row>" +
                VisibleCell + "<table:table-cell office:value-type=\"float\" office:value=\"42\"/></table:table-row>" +
                "<table:table-row><table:table-cell/><table:table-cell office:value-type=\"float\" office:value=\"12\"/></table:table-row>") +
            Sheet("Inventory", "<table:table-row>" + VisibleCell +
                "<table:table-cell office:value-type=\"float\" office:value=\"91\"/></table:table-row>"));
        var bytes = archive.ToArray();
        var result = OdsPreviewReader.Read(archive);
        Assert.False(result.Truncated);
        Assert.Equal(["Budget & design", "Inventory"], result.GridSheets.Select(sheet => sheet.Name));
        var first = result.GridSheets[0];
        Assert.Same(result.Sheets[0].Rows, first.Rows);
        Assert.Same(result.Sheets[1].Rows, result.GridSheets[1].Rows);
        Assert.Equal("42", first.ValueAt(new(1, 2)));
        Assert.Equal("12", first.ValueAt(new(2, 2)));
        Assert.Equal("91", result.GridSheets[1].ValueAt(new(1, 2)));
        var navigation = Assert.IsType<XlsxSheetNavigation>(first.Navigation);
        Assert.Equal(2, navigation.RowCount);
        Assert.Equal(2, navigation.ColumnCount);
        Assert.Equal(new XlsxGridCell(2, 2), navigation.Move(new(1, 2), 1, 0));
        Assert.Equal(new XlsxGridCell(1, 1), result.GridSheets[1].Navigation!.Select(new(1, 1)));
        Assert.Equal(bytes, archive.ToArray());
    }

    [Fact]
    public void CompleteHorizontalMergesReuseCachedRowsAndExactRangeNavigation()
    {
        const string cover = "<table:covered-table-cell/>";
        var cells = "<table:table-cell table:number-columns-spanned=\"3\"><text:p>Left</text:p></table:table-cell>" +
            cover + cover + VisibleCell +
            "<table:table-cell table:number-columns-spanned=\"3\"><text:p>Right</text:p></table:table-cell>" +
            cover + cover + VisibleCell;
        using var archive = Package(Sheet("Merged", "<table:table-row>" + cells + "</table:table-row>"));
        var before = archive.ToArray();
        var result = OdsPreviewReader.Read(archive);
        Assert.False(result.Truncated);
        var grid = Assert.Single(result.GridSheets);
        Assert.Same(Assert.Single(result.Sheets).Rows, grid.Rows);
        var navigation = Assert.IsType<XlsxSheetNavigation>(grid.Navigation);
        Assert.Equal(new XlsxGridCell(1, 1), navigation.Select(new(1, 2)));
        Assert.Equal(new XlsxGridCell(1, 5), navigation.Select(new(1, 7)));
        Assert.Equal("Left", grid.ValueAt(new(1, 1)));
        Assert.Equal("", grid.ValueAt(new(1, 2)));
        var initial = new XlsxGridSelection(new(1, 1), new(1, 1));
        var d1 = navigation.Extend(initial, 0, 1);
        Assert.Equal(new XlsxGridSelection(new(1, 1), new(1, 4)), d1);
        var e1 = navigation.Extend(d1, 0, 1);
        Assert.Equal(new XlsxGridSelection(new(1, 1), new(1, 5)), e1);
        Assert.Equal(new XlsxGridRectangle(1, 1, 1, 7), navigation.Cover(e1));
        Assert.Equal(new XlsxGridCell(1, 8), navigation.CollapseMove(e1, 0, 1));
        Assert.Equal(before, archive.ToArray());
    }

    [Theory]
    [InlineData(" table:visibility=\"filter\"", "", "<table:table-row><table:table-cell><text:p>Visible</text:p></table:table-cell></table:table-row>")]
    [InlineData(" table:style-name=\"unresolved-style\"", "", "<table:table-row><table:table-cell><text:p>Visible</text:p></table:table-cell></table:table-row>")]
    [InlineData("", "<table:table-column table:visibility=\"collapse\"/>", "<table:table-row><table:table-cell><text:p>Visible</text:p></table:table-cell></table:table-row>")]
    [InlineData("", "", "<table:table-row table:visibility=\"collapse\"><table:table-cell><text:p>Visible</text:p></table:table-cell></table:table-row>")]
    [InlineData("", "", "<table:table-row><table:table-cell table:number-columns-spanned=\"3\"><text:p>Visible</text:p></table:table-cell><table:covered-table-cell/></table:table-row>")]
    [InlineData("", "", "<table:table-row><table:table-cell><text:p>Visible</text:p></table:table-cell><table:covered-table-cell/></table:table-row>")]
    [InlineData("", "", "<table:table-row><table:table-cell table:formula=\"of:=1+1\" office:value-type=\"string\" office:string-value=\"Visible\"/></table:table-row>")]
    [InlineData("", "", "<table:table-row><table:table-cell><text:p><text:a xlink:href=\"https://fixture.invalid/inert\">Visible</text:a></text:p></table:table-cell></table:table-row>")]
    [InlineData("", "", "<table:table-row-group><table:table-row><table:table-cell><text:p>Visible</text:p></table:table-cell></table:table-row></table:table-row-group>")]
    [InlineData("", "<table:table-source xlink:href=\"file:///inert-fixture\"/>", "<table:table-row><table:table-cell><text:p>Visible</text:p></table:table-cell></table:table-row>")]
    public void UnsupportedCoordinatesOrActiveMarkupKeepOriginalTextWithoutGrid(string attributes, string prefix, string row)
    {
        using var archive = Package($"<table:table table:name=\"Ordinary check\"{attributes}>{prefix}{row}</table:table>" +
            Sheet("Another", VisibleRow));
        var before = archive.ToArray();
        var result = OdsPreviewReader.Read(archive);
        Assert.Equal(2, result.Sheets.Count);
        Assert.Contains("Visible", result.Sheets[0].Rows.SelectMany(values => values));
        Assert.Equal("Visible", result.Sheets[1].Rows[0][0]);
        Assert.Empty(result.GridSheets);
        Assert.Equal(before, archive.ToArray());
    }

    [Theory]
    [InlineData("", "", "<table:table-row table:number-rows-repeated=\"2\"><table:table-cell><text:p>Visible</text:p></table:table-cell></table:table-row>")]
    [InlineData("", "", "<table:table-row><table:table-cell table:number-columns-repeated=\"2\"><text:p>Visible</text:p></table:table-cell></table:table-row>")]
    public void CompleteOrdinaryRepeatsExposeTheExistingCachedCoordinates(string attributes, string prefix, string row)
    {
        using var archive = Package($"<table:table table:name=\"Ordinary check\"{attributes}>{prefix}{row}</table:table>" +
            Sheet("Another", VisibleRow));
        var before = archive.ToArray();
        var result = OdsPreviewReader.Read(archive);
        Assert.False(result.Truncated);
        Assert.Equal(2, result.GridSheets.Count);
        var first = result.GridSheets[0];
        Assert.Same(result.Sheets[0].Rows, first.Rows);
        Assert.Equal("Visible", first.ValueAt(new(1, 1)));
        Assert.Equal("Visible", result.GridSheets[1].ValueAt(new(1, 1)));
        var navigation = Assert.IsType<XlsxSheetNavigation>(first.Navigation);
        var rowRepeat = row.Contains("number-rows-repeated", StringComparison.Ordinal);
        Assert.Equal(rowRepeat ? 2 : 1, navigation.RowCount);
        Assert.Equal(rowRepeat ? 1 : 2, navigation.ColumnCount);
        Assert.Equal("Visible", first.ValueAt(rowRepeat ? new(2, 1) : new(1, 2)));
        Assert.Equal(before, archive.ToArray());
    }

    [Fact]
    public void IncompleteEmptyOrAmbiguousWorkbookDoesNotExposeAFalseGrid()
    {
        using var duplicate = Package(Sheet("Duplicate", VisibleRow) + Sheet("Duplicate", VisibleRow));
        Assert.Empty(OdsPreviewReader.Read(duplicate).GridSheets);
        using var empty = Package(Sheet("Empty", "") + Sheet("Visible", VisibleRow));
        Assert.Empty(OdsPreviewReader.Read(empty).GridSheets);
        using var truncated = Package(Sheet("Truncated", "<table:table-row><table:table-cell><text:p>" +
            new string('a', OdsPreviewReader.MaximumCellCharacters + 1) + "</text:p></table:table-cell></table:table-row>"));
        var bounded = OdsPreviewReader.Read(truncated);
        Assert.True(bounded.Truncated);
        Assert.Empty(bounded.GridSheets);
        using var unknown = Package("<table:named-expressions/>" + Sheet("Visible", VisibleRow));
        Assert.Empty(OdsPreviewReader.Read(unknown).GridSheets);
    }

    private static string Sheet(string name, string rows) => $"<table:table table:name=\"{name}\">{rows}</table:table>";

    private static MemoryStream Package(string sheets)
    {
        var stream = new MemoryStream();
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        using (var entry = archive.CreateEntry("content.xml").Open())
            entry.Write(Encoding.UTF8.GetBytes(Start + sheets + End));
        stream.Position = 0;
        return stream;
    }
}
