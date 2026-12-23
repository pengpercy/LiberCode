using System.IO.Compression;
using System.Text;
using LiberCode.Core.Preview;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class OdsRepeatedGridBoundaryTests
{
    private const string Start = """
        <office:document-content xmlns:office="urn:oasis:names:tc:opendocument:xmlns:office:1.0"
           xmlns:table="urn:oasis:names:tc:opendocument:xmlns:table:1.0"
           xmlns:text="urn:oasis:names:tc:opendocument:xmlns:text:1.0"
           xmlns:xlink="http://www.w3.org/1999/xlink"><office:body><office:spreadsheet>
        """;
    private const string End = "</office:spreadsheet></office:body></office:document-content>";

    [Fact]
    public void ExactMaximumGridUsesTheExistingCacheAndIndependentCoordinates()
    {
        var row = Row(Cell("7", "50"), "500");
        var result = Read(Sheet("Exact limits", row));
        Assert.False(result.Truncated);
        var sheet = Assert.Single(result.Sheets);
        var grid = Assert.Single(result.GridSheets);
        Assert.Same(sheet.Rows, grid.Rows);
        Assert.Equal(500, sheet.Rows.Count);
        Assert.All(sheet.Rows, row => Assert.Equal(50, row.Count));
        var navigation = Assert.IsType<XlsxSheetNavigation>(grid.Navigation);
        Assert.Equal(500, navigation.RowCount);
        Assert.Equal(50, navigation.ColumnCount);
        Assert.Equal("7", grid.ValueAt(new(500, 50)));
        Assert.Equal(new XlsxGridCell(500, 50), navigation.Move(new(499, 50), 1, 0));
        Assert.Equal(new XlsxGridCell(500, 49), navigation.Move(new(500, 50), 0, -1));
        Assert.Equal(new XlsxGridCell(1, 1), navigation.Select(new(1, 1)));
        Assert.Equal("7", grid.ValueAt(new(1, 1)));
    }

    [Theory]
    [InlineData("")]
    [InlineData("0")]
    [InlineData("01")]
    [InlineData("02")]
    [InlineData("+2")]
    [InlineData("-2")]
    [InlineData(" 2")]
    [InlineData("2 ")]
    [InlineData("2.0")]
    [InlineData("٢")]
    [InlineData("２")]
    [InlineData("2147483648")]
    [InlineData("9999999999999999999999")]
    public void MalformedOrNonCanonicalRepeatNeverGuessesCoordinateGrid(string repeat)
    {
        // Legacy text reading remains deliberately permissive; neither row nor
        // column can grant a grid based on a guessed or capped count.
        var rowResult = Read(Sheet("Rows", Row(Cell("value"), repeat)));
        var cellResult = Read(Sheet("Cells", Row(Cell("value", repeat))));
        Assert.Empty(rowResult.GridSheets);
        Assert.Empty(cellResult.GridSheets);
        Assert.Equal("value", Assert.Single(rowResult.Sheets).Rows[0][0]);
        Assert.Equal("value", Assert.Single(cellResult.Sheets).Rows[0][0]);
    }

    [Theory]
    [InlineData("501", "1", false)]
    [InlineData("1", "51", false)]
    [InlineData("499", "1", true)]
    [InlineData("1", "49", true)]
    public void IndividualAndCumulativeOverflowKeepOnlyExistingBoundedText(string rows, string columns, bool cumulative)
    {
        var content = cumulative && rows == "499" ? Row(Cell("first"), rows) + Row(Cell("last"), "2") :
            cumulative ? Row(Cell("first", columns) + Cell("last", "2")) : Row(Cell("first", columns), rows);
        var result = Read(Sheet("Overflow", content));
        Assert.True(result.Truncated);
        Assert.Empty(result.GridSheets);
        var sheet = Assert.Single(result.Sheets);
        Assert.InRange(sheet.Rows.Count, 1, OdsPreviewReader.MaximumRows);
        Assert.All(sheet.Rows, row => Assert.InRange(row.Count, 1, OdsPreviewReader.MaximumColumns));
        Assert.Equal("first", sheet.Rows[0][0]);
    }

    [Fact]
    public void CumulativeExactBoundAcrossDifferentRepeatsRetainsTailCoordinates()
    {
        var rows = Row(Cell("first", "49") + Cell("edge"), "499") +
            Row(Cell("last", "49") + Cell("last edge"));
        var result = Read(Sheet("Exact cumulative", rows));
        Assert.False(result.Truncated);
        var grid = Assert.Single(result.GridSheets);
        Assert.Same(Assert.Single(result.Sheets).Rows, grid.Rows);
        Assert.Equal("edge", grid.ValueAt(new(499, 50)));
        Assert.Equal("last", grid.ValueAt(new(500, 49)));
        Assert.Equal("last edge", grid.ValueAt(new(500, 50)));
    }

    [Fact]
    public void CharacterBudgetStillRejectsOtherwiseValidRepeatGrid()
    {
        var result = Read(Sheet("Text budget", Row(Cell(new string('x', OdsPreviewReader.MaximumCellCharacters), "50"), "500")));
        Assert.True(result.Truncated);
        Assert.Empty(result.GridSheets);
        var rows = Assert.Single(result.Sheets).Rows;
        Assert.InRange(rows.Count, 1, 499);
        Assert.True(rows.Sum(row => row.Sum(cell => cell.Length)) <= OdsPreviewReader.MaximumPreviewCharacters);
    }

    [Theory]
    [InlineData("""<table:table-row table:number-rows-repeated="2" table:visibility="collapse"><table:table-cell><text:p>value</text:p></table:table-cell></table:table-row>""")]
    [InlineData("""<table:table-row table:number-rows-repeated="2"><table:covered-table-cell/><table:table-cell><text:p>value</text:p></table:table-cell></table:table-row>""")]
    [InlineData("""<table:table-row><table:table-cell table:number-columns-repeated="2" table:number-columns-spanned="2"><text:p>value</text:p></table:table-cell></table:table-row>""")]
    [InlineData("""<table:table-row><table:table-cell table:number-columns-repeated="2" table:formula="of:=1+1" office:value-type="string" office:string-value="value"/></table:table-row>""")]
    [InlineData("""<table:table-row-group><table:table-row table:number-rows-repeated="2"><table:table-cell><text:p>value</text:p></table:table-cell></table:table-row></table:table-row-group>""")]
    [InlineData("""<table:table-row><table:table-cell table:number-columns-repeated="2"><text:p><text:a xlink:href="https://fixture.invalid/inert">value</text:a></text:p></table:table-cell></table:table-row>""")]
    [InlineData("""<table:table-column table:number-columns-repeated="2"/><table:table-row><table:table-cell table:number-columns-repeated="2"><text:p>value</text:p></table:table-cell></table:table-row>""")]
    public void RepetitionDoesNotRelaxOtherStructureRefusalsOrExposePartialWorkbook(string markup)
    {
        var ordinary = Sheet("Ordinary", Row(Cell("peer", "2"), "2"));
        var result = Read(ordinary + Sheet("Unsupported", markup));
        Assert.Equal(2, result.Sheets.Count);
        Assert.Contains("value", result.Sheets[1].Rows.SelectMany(row => row));
        Assert.Contains("peer", result.Sheets[0].Rows.SelectMany(row => row));
        Assert.Empty(result.GridSheets);
    }

    private static string Attr(string name, string? value) => value is null ? "" : $" table:{name}=\"{value}\"";
    private static string Cell(string text, string? repeat = null) =>
        $"<table:table-cell{Attr("number-columns-repeated", repeat)}><text:p>{text}</text:p></table:table-cell>";
    private static string Row(string cells, string? repeat = null) =>
        $"<table:table-row{Attr("number-rows-repeated", repeat)}>{cells}</table:table-row>";
    private static string Sheet(string name, string rows) => $"<table:table table:name=\"{name}\">{rows}</table:table>";

    private static OdsWorkbookPreview Read(string sheets)
    {
        using var archive = new MemoryStream();
        using (var zip = new ZipArchive(archive, ZipArchiveMode.Create, leaveOpen: true))
        using (var writer = new StreamWriter(zip.CreateEntry("content.xml").Open(), Encoding.UTF8))
            writer.Write(Start + sheets + End);
        var original = archive.ToArray();
        archive.Position = 0;
        var result = OdsPreviewReader.Read(archive);
        Assert.Equal(original, archive.ToArray());
        return result;
    }
}
