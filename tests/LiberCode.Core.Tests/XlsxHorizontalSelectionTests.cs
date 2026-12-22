using System.IO.Compression;
using System.Text;
using LiberCode.Core.Preview;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class XlsxHorizontalSelectionTests
{
    private const string Spreadsheet = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    private const string DocumentRelationships = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    private const string PackageRelationships = "http://schemas.openxmlformats.org/package/2006/relationships";

    [Fact]
    public void ExtendsShrinksAndCollapsesPastFrozenMergedCellAndHiddenColumn()
    {
        var bytes = Workbook();
        var original = bytes.ToArray();
        var sheet = XlsxPreviewReader.Read(bytes);
        var navigation = Assert.IsType<XlsxSheetNavigation>(sheet.Navigation);
        var start = new XlsxHorizontalSelection(new(1, 1), new(1, 1));
        var extended = navigation.ExtendHorizontal(start, 1);
        Assert.Equal(new XlsxHorizontalSelection(new(1, 1), new(1, 5)), extended);
        Assert.True(extended.IsRange);
        Assert.Equal("A1:E1", extended.Address);
        foreach (var column in new[] { 1, 2, 3, 5 }) Assert.True(navigation.Contains(extended, new(1, column)));
        Assert.False(navigation.Contains(extended, new(1, 4)));
        Assert.False(navigation.Contains(extended, new(1, 6)));
        Assert.False(navigation.Contains(extended, new(2, 1)));
        Assert.Equal(start, navigation.ExtendHorizontal(extended, -1));
        Assert.Equal(new XlsxGridCell(1, 6), navigation.Move(extended.Focus, 0, 1));
        Assert.Equal("42", sheet.ValueAt(extended.Focus));
        Assert.Equal(original, bytes);
    }

    [Fact]
    public void ReverseRangeAndBoundedEdgeRetainExactAnchorAndNeverWrap()
    {
        var navigation = Assert.IsType<XlsxSheetNavigation>(XlsxPreviewReader.Read(Workbook()).Navigation);
        var start = new XlsxHorizontalSelection(new(1, 5), new(1, 5));
        var reversed = navigation.ExtendHorizontal(start, -1);
        Assert.Equal(new XlsxHorizontalSelection(new(1, 5), new(1, 1)), reversed);
        Assert.Equal("E1:A1", reversed.Address);
        Assert.Equal(reversed, navigation.ExtendHorizontal(reversed, -1));
        Assert.Equal(start, navigation.ExtendHorizontal(reversed, 1));
        Assert.Equal(start, navigation.ExtendHorizontal(start, 0));
    }

    [Fact]
    public void MergeAnchoredInAnotherRowCannotInventHorizontalRange()
    {
        var navigation = Assert.IsType<XlsxSheetNavigation>(XlsxPreviewReader.Read(Workbook("E1:E2")).Navigation);
        var start = new XlsxHorizontalSelection(new(2, 3), new(2, 3));
        Assert.Equal(start, navigation.ExtendHorizontal(start, 1));
        Assert.Equal(new XlsxGridCell(1, 5), navigation.Move(start.Focus, 0, 1));
    }

    private static byte[] Workbook(string? additionalMerge = null)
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
                  <cols><col min="4" max="4" hidden="1"/></cols>
                  <sheetData>
                    <row r="1"><c r="A1"><v>1</v></c><c r="D1"><v>400</v></c><c r="E1"><v>42</v></c><c r="F1"><v>55</v></c></row>
                    <row r="2"><c r="A2"><v>20</v></c><c r="F2"><v>60</v></c></row>
                  </sheetData>
                  <mergeCells><mergeCell ref="A1:C1"/>{(additionalMerge is null ? "" : $"<mergeCell ref=\"{additionalMerge}\"/>")}</mergeCells>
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
