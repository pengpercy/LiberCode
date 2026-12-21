using System.Xml.Linq;
using LiberCode.Core.Preview;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class XlsxCachedDateTests
{
    private const string Spreadsheet = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";

    [Fact]
    public void FormatsTheKnownCachedShortDateWithoutChangingOrdinaryNumericCells()
    {
        var formats = Assert.IsType<XlsxPreviewDates>(XlsxPreviewDates.Create(Workbook(), Styles()));

        Assert.Equal("1/1/2026", formats.FormatCachedInteger("n", "1", "46023", hasFormula: false));
        Assert.Equal("46023", formats.FormatCachedInteger(null, null, "46023", hasFormula: false));
        Assert.Equal("46023", formats.FormatCachedInteger("n", "0", "46023", hasFormula: false));
        Assert.Equal("46023", formats.FormatCachedInteger("n", "2", "46023", hasFormula: false));
        Assert.Equal("46023", formats.FormatCachedInteger("n", "99", "46023", hasFormula: false));
        Assert.Equal("46023", formats.FormatCachedInteger("n", "1", "46023", hasFormula: true));
        Assert.Equal("46023.5", formats.FormatCachedInteger("n", "1", "46023.5", hasFormula: false));
    }

    [Theory]
    [InlineData("59", "2/28/1900")]
    [InlineData("60", "60")]
    [InlineData("61", "3/1/1900")]
    public void DoesNotInventExcelsFictitiousLeapDay(string serial, string expected)
    {
        var formats = Assert.IsType<XlsxPreviewDates>(XlsxPreviewDates.Create(Workbook(), Styles()));

        Assert.Equal(expected, formats.FormatCachedInteger(null, "1", serial, hasFormula: false));
    }

    [Fact]
    public void DoesNotGuessTheCalendarForAnUnsupportedWorkbookEpoch()
    {
        Assert.Null(XlsxPreviewDates.Create(Workbook("""<workbookPr date1904="1"/>"""), Styles()));
    }

    private static XElement Workbook(string metadata = "") =>
        XElement.Parse($"""<workbook xmlns="{Spreadsheet}">{metadata}</workbook>""");

    private static XElement Styles() => XElement.Parse($"""
        <styleSheet xmlns="{Spreadsheet}">
          <cellXfs count="3">
            <xf numFmtId="0"/>
            <xf numFmtId="14" applyNumberFormat="1"/>
            <xf numFmtId="165" applyNumberFormat="1"/>
          </cellXfs>
        </styleSheet>
        """);
}
