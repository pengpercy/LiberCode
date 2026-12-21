using System.IO.Compression;
using System.Text;
using LiberCode.Core.Preview;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class XlsxPreviewReaderTests
{
    private const string Spreadsheet = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    private const string DocumentRelationships = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    private const string PackageRelationships = "http://schemas.openxmlformats.org/package/2006/relationships";

    [Fact]
    public void ReadsTheNamedSheetWithInlineSharedAndCachedScalarDisplays()
    {
        var result = XlsxPreviewReader.Read(Package("""
            <row r="1">
              <c r="A1" t="inlineStr"><is><t>Research &amp; Ops</t></is></c>
              <c r="B1" t="s"><v>0</v></c>
              <c r="C1" t="inlineStr"><is><t>Budget</t></is></c>
            </row>
            <row r="2">
              <c r="A2"><v>4.25</v></c>
              <c r="C2"><f>A2*2</f><v>8.5</v></c>
            </row>
            """));

        Assert.Equal("Quarterly budget", result.Name);
        Assert.False(result.Truncated);
        Assert.Collection(result.Rows,
            row => Assert.Equal(["Research & Ops", "Local total", "Budget"], row),
            row => Assert.Equal(["4.25", "", "8.5"], row));
    }

    [Fact]
    public void KeepsTheFirstFiveHundredRealRowsAndReportsThePreviewLimit()
    {
        var rows = string.Concat(Enumerable.Range(1, 501).Select(index => FormattableString.Invariant(
            $"<row r=\"{index}\"><c r=\"A{index}\"><v>{index}</v></c></row>")));

        var result = XlsxPreviewReader.Read(Package(rows));

        Assert.True(result.Truncated);
        Assert.Equal(500, result.Rows.Count);
        Assert.Equal("1", Assert.Single(result.Rows[0]));
        Assert.Equal("500", Assert.Single(result.Rows[^1]));
    }

    [Fact]
    public void DoesNotPresentAnUnsupportedChartSheetAsCellData()
    {
        Assert.Throws<InvalidDataException>(() => XlsxPreviewReader.Read(Package("", chartSheet: true)));
    }

    [Fact]
    public void DoesNotPresentAnIncompleteXlsxArchiveAsAnEmptySheet()
    {
        var complete = Package("""<row r="1"><c r="A1"><v>42</v></c></row>""");
        Assert.Throws<InvalidDataException>(() => XlsxPreviewReader.Read(complete[..^15]));
    }

    private static byte[] Package(string rows, bool chartSheet = false)
    {
        var sheetType = chartSheet ? "chartsheet" : "worksheet";
        var sheetPart = chartSheet ? "chartsheets/sheet1.xml" : "worksheets/sheet1.xml";
        using var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            Put("[Content_Types].xml", $"""
                <Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types">
                  <Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/>
                  <Default Extension="xml" ContentType="application/xml"/>
                  <Override PartName="/xl/workbook.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml"/>
                  <Override PartName="/xl/{sheetPart}" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.{sheetType}+xml"/>
                  <Override PartName="/xl/sharedStrings.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.sharedStrings+xml"/>
                </Types>
                """);
            Put("_rels/.rels", $"""
                <Relationships xmlns="{PackageRelationships}">
                  <Relationship Id="rId1" Type="{DocumentRelationships}/officeDocument" Target="xl/workbook.xml"/>
                </Relationships>
                """);
            Put("xl/workbook.xml", $"""
                <workbook xmlns="{Spreadsheet}" xmlns:r="{DocumentRelationships}">
                  <sheets><sheet name="Quarterly budget" sheetId="1" r:id="rId1"/></sheets>
                </workbook>
                """);
            Put("xl/_rels/workbook.xml.rels", $"""
                <Relationships xmlns="{PackageRelationships}">
                  <Relationship Id="rId1" Type="{DocumentRelationships}/{sheetType}" Target="{sheetPart}"/>
                  <Relationship Id="rId2" Type="{DocumentRelationships}/sharedStrings" Target="sharedStrings.xml"/>
                </Relationships>
                """);
            Put("xl/sharedStrings.xml", $"""
                <sst xmlns="{Spreadsheet}" count="1" uniqueCount="1">
                  <si><r><t xml:space="preserve">Local </t></r><r><t>total</t></r></si>
                </sst>
                """);
            Put("xl/" + sheetPart, chartSheet
                ? $"""<chartsheet xmlns="{Spreadsheet}"><sheetViews><sheetView workbookViewId="0"/></sheetViews></chartsheet>"""
                : $"""<worksheet xmlns="{Spreadsheet}"><sheetData>{rows}</sheetData></worksheet>""");

            void Put(string path, string content)
            {
                using var writer = new StreamWriter(zip.CreateEntry(path, CompressionLevel.NoCompression).Open(),
                    new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
                writer.Write(content);
            }
        }
        return stream.ToArray();
    }
}
