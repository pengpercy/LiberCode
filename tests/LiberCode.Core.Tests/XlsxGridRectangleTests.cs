using System.IO.Compression;
using System.Text;
using LiberCode.Core.Preview;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class XlsxGridRectangleTests
{
    private const string Spreadsheet = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    private const string DocumentRelationships = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    private const string PackageRelationships = "http://schemas.openxmlformats.org/package/2006/relationships";

    [Fact]
    public void FrozenHorizontalTwoMergeSequenceRetainsRawFocusAndShrinks()
    {
        var navigation = Navigation("A1:C1", "E1:G1");
        var start = new XlsxGridSelection(new(1, 1), new(1, 1));
        var toD1 = navigation.Extend(start, 0, 1);
        Assert.Equal(new XlsxGridSelection(new(1, 1), new(1, 4)), toD1);
        var toE1 = navigation.Extend(toD1, 0, 1);
        Assert.Equal(new XlsxGridSelection(new(1, 1), new(1, 5)), toE1);
        var toH1 = navigation.Extend(toE1, 0, 1);
        Assert.Equal(new XlsxGridSelection(new(1, 1), new(1, 8)), toH1);
        var toG1 = navigation.Extend(toH1, 0, -1);
        Assert.Equal(new XlsxGridSelection(new(1, 1), new(1, 7)), toG1);
        Assert.Equal(toD1, navigation.Extend(toG1, 0, -1));
        Assert.Equal(start, navigation.Extend(toD1, 0, -1));
        Assert.Equal(start, navigation.Extend(new(new(1, 1), new(1, 3)), 0, -1));
        Assert.Equal(new XlsxGridCell(1, 8), navigation.CollapseMove(toE1, 0, 1));
    }

    [Fact]
    public void FrozenMixedAxisSequenceExpandsThenShrinksActualCoveredRectangle()
    {
        var navigation = Navigation("B2:D3");
        var selection = new XlsxGridSelection(new(2, 2), new(2, 2));
        selection = navigation.Extend(selection, 0, 1);
        Assert.Equal(new XlsxGridSelection(new(2, 2), new(2, 5)), selection);
        Assert.Equal(new XlsxGridRectangle(2, 2, 3, 5), navigation.Cover(selection));
        selection = navigation.Extend(selection, 1, 0);
        Assert.Equal(new XlsxGridSelection(new(2, 2), new(4, 5)), selection);
        var covered = navigation.Cover(selection)!.Value;
        Assert.Equal(new XlsxGridRectangle(2, 2, 4, 5), covered);
        Assert.True(navigation.Contains(covered, new(3, 5)));
        Assert.False(navigation.Contains(covered, new(4, 1)));
        foreach (var delta in new[] { (-1, 0), (-1, 0), (1, 0), (0, -1), (0, -1) })
            selection = navigation.Extend(selection, delta.Item1, delta.Item2);
        Assert.Equal(new XlsxGridSelection(new(2, 2), new(2, 1)), selection);
        Assert.Equal(new XlsxGridRectangle(2, 1, 3, 4), navigation.Cover(selection));
        Assert.Equal(new XlsxGridCell(2, 1), navigation.CollapseMove(selection, 0, -1));
    }

    [Fact]
    public void CoverageGrowsMonotonicallyAcrossTouchingRectangleAndExcludesHiddenCells()
    {
        var navigation = Navigation("B1:C2", "D2:E3");
        var selection = new XlsxGridSelection(new(1, 1), new(2, 4));
        Assert.Equal(new XlsxGridRectangle(1, 1, 3, 5), navigation.Cover(selection));
        var hidden = Assert.IsType<XlsxSheetNavigation>(XlsxPreviewReader.Read(Workbook(true, "A1:C1")).Navigation);
        var start = new XlsxGridSelection(new(1, 1), new(1, 1));
        var extended = hidden.Extend(start, 0, 1);
        Assert.Equal(new XlsxGridSelection(new(1, 1), new(1, 5)), extended);
        Assert.False(hidden.Contains(hidden.Cover(extended)!.Value, new(1, 4)));
        Assert.Equal(start, hidden.Extend(extended, 0, -1));
    }

    [Fact]
    public void EntirelyHiddenMergeCannotExpandVisibleRectangleButVisibleMergeStillDoes()
    {
        var hidden = Assert.IsType<XlsxSheetNavigation>(XlsxPreviewReader.Read(
            WorkbookWithHidden(2, 3, "B1:C3")).Navigation);
        var selection = new XlsxGridSelection(new(1, 1), new(1, 4));
        var covered = hidden.Cover(selection)!.Value;
        Assert.Equal(new XlsxGridRectangle(1, 1, 1, 4), covered);
        Assert.False(hidden.Contains(covered, new(2, 1)));
        Assert.False(hidden.Contains(covered, new(2, 4)));

        var partlyVisible = Assert.IsType<XlsxSheetNavigation>(XlsxPreviewReader.Read(
            WorkbookWithHidden(2, 3, "A1:C3")).Navigation);
        covered = partlyVisible.Cover(selection)!.Value;
        Assert.Equal(new XlsxGridRectangle(1, 1, 3, 4), covered);
        Assert.True(partlyVisible.Contains(covered, new(3, 1)));
        Assert.False(partlyVisible.Contains(covered, new(3, 2)));
    }

    [Fact]
    public void InvalidAndBoundedEdgeSelectionNeverWrapsOrCreatesCopyAuthority()
    {
        var navigation = Navigation("F4:H4");
        var end = new XlsxGridSelection(new(4, 6), new(4, 6));
        Assert.Equal(end, navigation.Extend(end, 0, 1));
        Assert.Equal(end, navigation.Extend(end, 1, 0));
        var invalid = new XlsxGridSelection(new(4, 6), new(500, 50));
        Assert.Null(navigation.Cover(invalid));
        Assert.Equal(invalid, navigation.Extend(invalid, 0, 1));
        Assert.Null(navigation.CollapseMove(invalid, 0, 1));
        Assert.Equal(end, navigation.Extend(end, int.MinValue, 1));
    }

    private static XlsxSheetNavigation Navigation(params string[] merges) =>
        Assert.IsType<XlsxSheetNavigation>(XlsxPreviewReader.Read(Workbook(false, merges)).Navigation);

    private static byte[] Workbook(bool hidden, params string[] merges) =>
        WorkbookWithHidden(hidden ? 4 : 0, hidden ? 4 : 0, merges);

    private static byte[] WorkbookWithHidden(int hiddenFirst, int hiddenLast, params string[] merges)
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
                  {(hiddenFirst > 0 ? $"<cols><col min=\"{hiddenFirst}\" max=\"{hiddenLast}\" hidden=\"1\"/></cols>" : "")}
                  <sheetData>
                    <row r="1"><c r="A1"><v>1</v></c><c r="H1"><v>8</v></c></row>
                    <row r="2"><c r="A2"><v>21</v></c><c r="H2"><v>28</v></c></row>
                    <row r="3"><c r="A3"><v>31</v></c><c r="H3"><v>38</v></c></row>
                    <row r="4"><c r="A4"><v>41</v></c><c r="H4"><v>48</v></c></row>
                  </sheetData>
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
