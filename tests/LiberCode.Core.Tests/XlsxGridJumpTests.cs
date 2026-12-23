using System.IO.Compression;
using System.Text;
using LiberCode.Core.Preview;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class XlsxGridJumpTests
{
    private const string Spreadsheet = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    private const string DocumentRelationships = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    private const string PackageRelationships = "http://schemas.openxmlformats.org/package/2006/relationships";

    [Fact]
    public void FrozenMergedTitleJumpsToCachedBottomThenRightWithoutChangingAnchor()
    {
        var navigation = Navigation(merges: ["A1:E1"]);
        var start = new XlsxGridSelection(new(1, 1), new(1, 1));
        var bottom = navigation.ExtendToCachedEdge(start, 1, 0);
        Assert.Equal(new XlsxGridSelection(new(1, 1), new(20, 1)), bottom);
        var right = navigation.ExtendToCachedEdge(bottom, 0, 1);
        Assert.Equal(new XlsxGridSelection(new(1, 1), new(20, 5)), right);
        Assert.Equal(new XlsxGridRectangle(1, 1, 20, 5), navigation.Cover(right));
        Assert.Equal(start, navigation.ExtendToCachedEdge(navigation.ExtendToCachedEdge(right, 0, -1), -1, 0));
    }

    [Fact]
    public void TrailingAndLeadingHiddenEdgesResolveToVisibleCachedCoordinates()
    {
        var navigation = Navigation(hiddenRows: [1, 19, 20], hiddenCols: [1, 5]);
        var start = new XlsxGridSelection(new(2, 2), new(2, 2));
        var bottom = navigation.ExtendToCachedEdge(start, 1, 0);
        Assert.Equal(new XlsxGridSelection(new(2, 2), new(18, 2)), bottom);
        var right = navigation.ExtendToCachedEdge(bottom, 0, 1);
        Assert.Equal(new XlsxGridSelection(new(2, 2), new(18, 4)), right);
        Assert.Equal(start, navigation.ExtendToCachedEdge(navigation.ExtendToCachedEdge(right, 0, -1), -1, 0));
        Assert.False(navigation.Contains(navigation.Cover(right)!.Value, new(19, 4)));
        Assert.False(navigation.Contains(navigation.Cover(right)!.Value, new(18, 5)));
    }

    [Fact]
    public void RawFocusInsideMergeIsRetainedAndCoveredSeparately()
    {
        var navigation = Navigation(merges: ["D19:E20"]);
        var start = new XlsxGridSelection(new(17, 4), new(17, 4));
        var bottom = navigation.ExtendToCachedEdge(start, 1, 0);
        Assert.Equal(new XlsxGridSelection(new(17, 4), new(20, 4)), bottom);
        Assert.Equal(new XlsxGridRectangle(17, 4, 20, 5), navigation.Cover(bottom));
        var right = navigation.ExtendToCachedEdge(bottom, 0, 1);
        Assert.Equal(new XlsxGridSelection(new(17, 4), new(20, 5)), right);
        Assert.Equal(new XlsxGridRectangle(17, 4, 20, 5), navigation.Cover(right));
    }

    [Fact]
    public void JumpInsideAnchorMergeKeepsRawRangeNotOrdinaryShiftStep()
    {
        var navigation = Navigation(merges: ["A1:E1"]);
        var start = new XlsxGridSelection(new(1, 1), new(1, 1));
        Assert.Equal(start, navigation.Extend(start, 0, 1));
        var jump = navigation.ExtendToCachedEdge(start, 0, 1);
        Assert.Equal(new XlsxGridSelection(new(1, 1), new(1, 5)), jump);
        Assert.Equal(new XlsxGridRectangle(1, 1, 1, 5), navigation.Cover(jump));
        Assert.True(jump.IsRange);
        Assert.Equal(start, navigation.ExtendToCachedEdge(jump, 0, -1));
        Assert.Equal(new XlsxGridSelection(new(1, 1), new(2, 1)), navigation.Extend(start, 1, 0));
    }

    [Fact]
    public void InvalidOrHiddenSelectionAndNonUnitDirectionRemainUnchanged()
    {
        var navigation = Navigation(hiddenRows: [3], hiddenCols: [4], merges: ["A1:B1"]);
        foreach (var invalid in new[] {
            new XlsxGridSelection(new(1, 2), new(1, 2)), // noncanonical anchor
            new XlsxGridSelection(new(3, 1), new(3, 1)), // hidden anchor
            new XlsxGridSelection(new(1, 1), new(2, 4)), // hidden focus
            new XlsxGridSelection(new(1, 1), new(21, 1)), // uncached focus
            new XlsxGridSelection(new(0, 1), new(1, 1)), // invalid anchor
        })
        {
            Assert.Null(navigation.Cover(invalid));
            Assert.Equal(invalid, navigation.ExtendToCachedEdge(invalid, 0, 1));
        }
        var start = new XlsxGridSelection(new(1, 1), new(1, 1));
        foreach (var (rows, columns) in new[] { (0, 0), (1, 1), (-1, -1), (2, 0), (0, int.MinValue) })
            Assert.Equal(start, navigation.ExtendToCachedEdge(start, rows, columns));
    }

    [Fact]
    public void RepeatedJumpAtEdgeDoesNotWrapOrChangeOrthogonalFocus()
    {
        var navigation = Navigation();
        var start = new XlsxGridSelection(new(6, 3), new(20, 5));
        Assert.Equal(start, navigation.ExtendToCachedEdge(start, 1, 0));
        Assert.Equal(start, navigation.ExtendToCachedEdge(start, 0, 1));
        Assert.Equal(new XlsxGridSelection(new(6, 3), new(1, 5)), navigation.ExtendToCachedEdge(start, -1, 0));
        Assert.Equal(new XlsxGridSelection(new(6, 3), new(20, 1)), navigation.ExtendToCachedEdge(start, 0, -1));
    }

    private static XlsxSheetNavigation Navigation(int[]? hiddenRows = null, int[]? hiddenCols = null, string[]? merges = null)
    {
        hiddenRows ??= [];
        hiddenCols ??= [];
        return Assert.IsType<XlsxSheetNavigation>(XlsxPreviewReader.Read(Workbook(hiddenRows, hiddenCols, merges ?? [])).Navigation);
    }

    private static byte[] Workbook(int[] hiddenRows, int[] hiddenCols, string[] merges)
    {
        var hiddenColumns = hiddenCols.Length == 0 ? "" : "<cols>" + string.Concat(hiddenCols.Select(i => $"<col min=\"{i}\" max=\"{i}\" hidden=\"1\"/>")) + "</cols>";
        var rows = string.Concat(Enumerable.Range(1, 20).Select(r =>
            $"<row r=\"{r}\" hidden=\"{(hiddenRows.Contains(r) ? 1 : 0)}\">" +
            string.Concat(Enumerable.Range(1, 5).Select(c => $"<c r=\"{(char)('A' + c - 1)}{r}\"><v>{r * 10 + c}</v></c>")) + "</row>"));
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
                  {hiddenColumns}
                  <sheetData>{rows}</sheetData>
                  <mergeCells>{string.Concat(merges.Select(merge => $"<mergeCell ref=\"{merge}\"/>"))}</mergeCells>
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
