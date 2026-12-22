using System.IO.Compression;
using System.Text;
using LiberCode.Core.Preview;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class XlsxSheetNavigationTests
{
    private const string Spreadsheet = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    private const string DocumentRelationships = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    private const string PackageRelationships = "http://schemas.openxmlformats.org/package/2006/relationships";

    [Fact]
    public void SelectsTheFrozenHiddenRowAndMergedAnchorFromTheActualCachedWorksheet()
    {
        // Frozen sheet-cells.test.ts:13: request D3 with rows3–4 hidden,
        // hidden merge D3:E4 and visible merge C5:E5.
        var bytes = Workbook("D3:E4", "C5:E5");
        var snapshot = bytes.ToArray();
        var sheet = XlsxPreviewReader.Read(bytes);
        var navigation = Assert.IsType<XlsxSheetNavigation>(sheet.Navigation);
        Assert.Equal(new XlsxGridCell(5, 3), navigation.Select(new(3, 4)));
        Assert.Equal(new XlsxGridCell(5, 3), navigation.Select(new(5, 5)));
        Assert.Equal(new XlsxGridCell(5, 3), navigation.Move(new(2, 4), 1, 0));
        Assert.Equal(new XlsxGridCell(5, 6), navigation.Move(new(5, 3), 0, 1));
        Assert.Equal(new XlsxGridCell(2, 3), navigation.Move(new(2, 1), 0, 1));
        Assert.False(navigation.IsVisibleRow(3));
        Assert.False(navigation.IsVisibleRow(4));
        Assert.False(navigation.IsVisibleColumn(2));
        Assert.Equal("42", sheet.ValueAt(new(5, 3)));
        Assert.Equal("", sheet.ValueAt(new(5, 4)));
        Assert.Equal("22", sheet.ValueAt(new(2, 4)));
        Assert.Equal("C5", navigation.Select(new(3, 4))!.Value.Address);
        Assert.Equal(snapshot, bytes);
    }

    [Theory]
    [InlineData("C5:E5", "D5:F5")] // overlapping merges
    [InlineData("C5:XFD5", "D3:E4")] // beyond the admitted preview width
    [InlineData("B5:C5", "D3:E4")] // partially visible merge with hidden anchor
    [InlineData("C5:../E5", "D3:E4")] // malformed coordinate, no path interpretation
    public void MalformedNavigationFallsBackToTheExistingCachedTextProjection(string first, string second)
    {
        var bytes = Workbook(first, second);
        var sheet = XlsxPreviewReader.Read(bytes);
        Assert.Null(sheet.Navigation);
        Assert.Equal("42", sheet.ValueAt(new(5, 3)));
        Assert.Equal("22", sheet.ValueAt(new(2, 4)));
        Assert.False(sheet.Truncated);
    }

    [Fact]
    public void TruncatedCachedCellDoesNotOfferTheGridOrHideTheTextWarning()
    {
        var sheet = XlsxPreviewReader.Read(Workbook("D3:E4", "C5:E5",
            new string('x', XlsxPreviewReader.MaximumCellCharacters + 1)));
        Assert.True(sheet.Truncated);
        Assert.Null(sheet.Navigation);
        Assert.Equal(XlsxPreviewReader.MaximumCellCharacters, sheet.ValueAt(new(5, 3)).Length);
    }

    private static byte[] Workbook(string first, string second, string cached = "42")
    {
        using var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            Put("[Content_Types].xml", """
                <Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types">
                  <Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/>
                  <Default Extension="xml" ContentType="application/xml"/>
                  <Override PartName="/xl/workbook.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml"/>
                </Types>
                """);
            Put("_rels/.rels", $"""
                <Relationships xmlns="{PackageRelationships}">
                  <Relationship Id="workbook" Type="{DocumentRelationships}/officeDocument" Target="xl/workbook.xml"/>
                </Relationships>
                """);
            Put("xl/workbook.xml", $"""
                <workbook xmlns="{Spreadsheet}" xmlns:r="{DocumentRelationships}">
                  <sheets><sheet name="Grid fixture" sheetId="1" r:id="sheet"/></sheets>
                </workbook>
                """);
            Put("xl/_rels/workbook.xml.rels", $"""
                <Relationships xmlns="{PackageRelationships}">
                  <Relationship Id="sheet" Type="{DocumentRelationships}/worksheet" Target="worksheets/sheet1.xml"/>
                </Relationships>
                """);
            Put("xl/worksheets/sheet1.xml", $"""
                <worksheet xmlns="{Spreadsheet}">
                  <cols><col min="2" max="2" hidden="1"/></cols>
                  <sheetData>
                    <row r="1"><c r="A1"><v>1</v></c></row>
                    <row r="2"><c r="A2"><v>20</v></c><c r="B2"><v>2000</v></c><c r="C2"><v>21</v></c><c r="D2"><v>22</v></c></row>
                    <row r="3" hidden="1"><c r="D3"><v>3000</v></c></row>
                    <row r="4" hidden="true"><c r="D4"><v>4000</v></c></row>
                    <row r="5"><c r="C5"><f>1+1</f><v>{cached}</v></c><c r="F5"><v>55</v></c></row>
                    <row r="6"><c r="A6"><v>60</v></c></row>
                  </sheetData>
                  <mergeCells count="2"><mergeCell ref="{first}"/><mergeCell ref="{second}"/></mergeCells>
                </worksheet>
                """);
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
