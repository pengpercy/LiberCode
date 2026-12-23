using System.IO.Compression;
using System.Text;
using LiberCode.Core.Preview;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class OdsRepeatedGridTests
{
    [Fact]
    public void CompleteOrdinaryRepeatedRowsAndCellsHaveIndependentCachedGridCoordinates()
    {
        using var source = new MemoryStream();
        using (var zip = new ZipArchive(source, ZipArchiveMode.Create, leaveOpen: true))
        using (var writer = new StreamWriter(zip.CreateEntry("content.xml").Open(), Encoding.UTF8))
            writer.Write("""
                <office:document-content xmlns:office="urn:oasis:names:tc:opendocument:xmlns:office:1.0"
                    xmlns:table="urn:oasis:names:tc:opendocument:xmlns:table:1.0"
                    xmlns:text="urn:oasis:names:tc:opendocument:xmlns:text:1.0">
                  <office:body><office:spreadsheet>
                    <table:table table:name="Repeated cached values">
                      <table:table-row>
                        <table:table-cell><text:p>Header</text:p></table:table-cell>
                        <table:table-cell><text:p>First</text:p></table:table-cell>
                        <table:table-cell><text:p>Second</text:p></table:table-cell>
                      </table:table-row>
                      <table:table-row table:number-rows-repeated="2">
                        <table:table-cell><text:p>January</text:p></table:table-cell>
                        <table:table-cell table:number-columns-repeated="2" office:value-type="float" office:value="12"/>
                      </table:table-row>
                    </table:table>
                  </office:spreadsheet></office:body>
                </office:document-content>
                """);
        source.Position = 0;
        var original = source.ToArray();
        var result = OdsPreviewReader.Read(source);
        Assert.False(result.Truncated);
        var sheet = Assert.Single(result.Sheets);
        Assert.Equal("Repeated cached values", sheet.Name);
        Assert.Equal(3, sheet.Rows.Count);
        Assert.Equal(new[] { "Header", "First", "Second" }, sheet.Rows[0]);
        Assert.Equal(new[] { "January", "12", "12" }, sheet.Rows[1]);
        Assert.Equal(new[] { "January", "12", "12" }, sheet.Rows[2]);
        Assert.Equal(original, source.ToArray());

        Assert.True(result.GridSheets.Count == 1,
            "native ODS repeated grid red: existing complete cached repeat expansion lacks corresponding selectable grid");
        var grid = Assert.Single(result.GridSheets);
        Assert.Same(sheet.Rows, grid.Rows);
        Assert.Equal("12", grid.ValueAt(new(2, 2)));
        Assert.Equal("12", grid.ValueAt(new(3, 3)));
        var navigation = Assert.IsType<XlsxSheetNavigation>(grid.Navigation);
        Assert.Equal(3, navigation.RowCount);
        Assert.Equal(3, navigation.ColumnCount);
        Assert.Equal(new XlsxGridCell(3, 3), navigation.Move(new(2, 3), 1, 0));
        Assert.Equal(new XlsxGridCell(2, 3), navigation.Move(new(3, 3), -1, 0));
        Assert.Equal(original, source.ToArray());
    }
}
