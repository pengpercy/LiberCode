using System.IO.Compression;
using System.Text;
using LiberCode.Core.Preview;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class XlsxSheetChoiceTests
{
    private const string Spreadsheet = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    private const string DocumentRelationships = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    private const string PackageRelationships = "http://schemas.openxmlformats.org/package/2006/relationships";
    private const string First = "Opening balance";
    private const string Second = "税额";
    private const string Third = "Closing balance";

    [Fact]
    public void KeepsWorkbookOrderAndReadsOnlyTheSelectedSheetWithoutChangingTheFirst()
    {
        var snapshot = Package(secondValue: "27.5");
        var workbook = XlsxPreviewReader.Open(snapshot);

        Assert.Equal([First, Second, Third], workbook.Choices.Select(choice => choice.Name));
        AssertSheet(First, "125", workbook.ReadFirst());
        AssertSheet(Second, "27.5", workbook.ReadSheet(workbook.Choices[1]));
        AssertSheet(Third, "152.5", workbook.ReadSheet(workbook.Choices[2]));
        AssertSheet(First, "125", workbook.ReadFirst());
        AssertSheet(First, "125", XlsxPreviewReader.Read(snapshot));
    }

    [Fact]
    public void DoesNotAcceptTheSameNamedChoiceFromAnotherWorkbook()
    {
        var selected = XlsxPreviewReader.Open(Package(secondValue: "27.5"));
        var other = XlsxPreviewReader.Open(Package(secondValue: "18.75"));

        Assert.Equal(selected.Choices[1].Name, other.Choices[1].Name);
        Assert.Throws<InvalidDataException>(() => selected.ReadSheet(other.Choices[1]));
        AssertSheet(Second, "27.5", selected.ReadSheet(selected.Choices[1]));
        AssertSheet(Second, "18.75", other.ReadSheet(other.Choices[1]));
    }

    [Fact]
    public void DoesNotParseUnselectedWorksheetDataUntilThatChoiceIsRequested()
    {
        var workbook = XlsxPreviewReader.Open(Package(secondValue: null));

        // The workbook metadata remains sound. An incomplete second worksheet
        // must fail only when explicitly requested, not suppress its peers.
        Assert.Equal([First, Second, Third], workbook.Choices.Select(choice => choice.Name));
        AssertSheet(First, "125", workbook.ReadFirst());
        AssertSheet(Third, "152.5", workbook.ReadSheet(workbook.Choices[2]));
        Assert.Throws<InvalidDataException>(() => workbook.ReadSheet(workbook.Choices[1]));
        AssertSheet(First, "125", workbook.ReadFirst());
    }

    [Fact]
    public void VerifiesMemberBytesOnlyForTheRequestedWorksheet()
    {
        var snapshot = Package(secondValue: "27.5");
        var cachedValue = "<v>27.5</v>"u8;
        var payload = snapshot.AsSpan().IndexOf(cachedValue);
        Assert.True(payload >= 0);
        Assert.Equal(-1, snapshot.AsSpan(payload + cachedValue.Length).IndexOf(cachedValue));
        // Ordinary one-byte data damage in a stored member: the XML is still
        // readable and its ZIP metadata is unchanged, but its checksum is not.
        snapshot[payload + 3] = (byte)'3';

        var workbook = XlsxPreviewReader.Open(snapshot);

        Assert.Equal([First, Second, Third], workbook.Choices.Select(choice => choice.Name));
        AssertSheet(First, "125", workbook.ReadFirst());
        AssertSheet(Third, "152.5", workbook.ReadSheet(workbook.Choices[2]));
        Assert.Throws<InvalidDataException>(() => workbook.ReadSheet(workbook.Choices[1]));
    }

    [Fact]
    public void CompleteAuthorizedFirstWorksheetHasNavigationDespiteWorkbookSummaryHint()
    {
        var snapshot = Package(secondValue: "27.5");
        var workbook = XlsxPreviewReader.Open(snapshot);
        var first = workbook.ReadFirst();
        Assert.True(first.Truncated); // Preserve the existing first-sheet text summary.
        Assert.NotNull(first.Navigation);
        Assert.Equal(new XlsxGridCell(1, 1), first.Navigation.Select(new(1, 1)));
        Assert.Equal("125", first.Rows[0][0]);
        Assert.NotNull(workbook.ReadSheet(workbook.Choices[0]).Navigation);
        Assert.NotNull(workbook.ReadSheet(workbook.Choices[1]).Navigation);
        Assert.False(workbook.ReadSheet(workbook.Choices[1]).Truncated);
        Assert.NotNull(XlsxPreviewReader.Read(snapshot).Navigation);
    }

    [Fact]
    public void ActualFirstWorksheetTruncationStillRefusesNavigation()
    {
        var xml = $"""<worksheet xmlns="{Spreadsheet}"><sheetData><row r="1"><c r="A1"><v>125</v></c></row><row r="10000"><c r="A10000"><v>99</v></c></row></sheetData></worksheet>""";
        var workbook = XlsxPreviewReader.Open(Package("27.5", firstXml: xml));
        Assert.True(workbook.ReadFirst().Truncated);
        Assert.Null(workbook.ReadFirst().Navigation);
        Assert.True(workbook.ReadSheet(workbook.Choices[0]).Truncated);
        Assert.Null(workbook.ReadSheet(workbook.Choices[0]).Navigation);
        Assert.NotNull(workbook.ReadSheet(workbook.Choices[1]).Navigation);
    }

    [Fact]
    public void HiddenOrAmbiguousFirstSelectionDoesNotGainNavigation()
    {
        foreach (var firstAttributes in new[] { " state=\"hidden\"", "" })
        {
            var workbook = XlsxPreviewReader.Open(Package("27.5", firstAttributes: firstAttributes,
                duplicateFirstLabel: firstAttributes.Length == 0));
            Assert.Empty(workbook.Choices);
            Assert.True(workbook.ReadFirst().Truncated);
            Assert.Null(workbook.ReadFirst().Navigation);
        }
    }

    [Fact]
    public void InvalidLaterWorksheetDoesNotSuppressCompleteFirstOrAdmitBadWorksheet()
    {
        var workbook = XlsxPreviewReader.Open(Package(secondValue: null));
        Assert.NotNull(workbook.ReadFirst().Navigation);
        Assert.Throws<InvalidDataException>(() => workbook.ReadSheet(workbook.Choices[1]));
        Assert.NotNull(workbook.ReadSheet(workbook.Choices[2]).Navigation);
    }

    private static void AssertSheet(string name, string value, XlsxSheetPreview sheet)
    {
        Assert.Equal(name, sheet.Name);
        Assert.Equal(value, Assert.Single(Assert.Single(sheet.Rows)));
    }

    private static byte[] Package(string? secondValue, string? firstXml = null, string firstAttributes = "",
        bool duplicateFirstLabel = false)
    {
        using var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            Put("[Content_Types].xml", """
                <Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types">
                  <Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/>
                  <Default Extension="xml" ContentType="application/xml"/>
                  <Override PartName="/xl/workbook.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml"/>
                  <Override PartName="/xl/worksheets/sheet1.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml"/>
                  <Override PartName="/xl/worksheets/sheet2.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml"/>
                  <Override PartName="/xl/worksheets/sheet3.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml"/>
                </Types>
                """);
            Put("_rels/.rels", $"""
                <Relationships xmlns="{PackageRelationships}">
                  <Relationship Id="rId1" Type="{DocumentRelationships}/officeDocument" Target="xl/workbook.xml"/>
                </Relationships>
                """);
            Put("xl/workbook.xml", $"""
                <workbook xmlns="{Spreadsheet}" xmlns:r="{DocumentRelationships}"><sheets>
                  <sheet name="{First}" sheetId="1" r:id="rId1"{firstAttributes}/>
                  <sheet name="{(duplicateFirstLabel ? First : Second)}" sheetId="2" r:id="rId2"/>
                  <sheet name="{Third}" sheetId="3" r:id="rId3"/>
                </sheets></workbook>
                """);
            // The relationship order is intentionally different from the
            // workbook's declared sheet order.
            Put("xl/_rels/workbook.xml.rels", $"""
                <Relationships xmlns="{PackageRelationships}">
                  <Relationship Id="rId3" Type="{DocumentRelationships}/worksheet" Target="worksheets/sheet3.xml"/>
                  <Relationship Id="rId1" Type="{DocumentRelationships}/worksheet" Target="worksheets/sheet1.xml"/>
                  <Relationship Id="rId2" Type="{DocumentRelationships}/worksheet" Target="worksheets/sheet2.xml"/>
                </Relationships>
                """);
            Put("xl/worksheets/sheet1.xml", firstXml ?? Worksheet("125"));
            Put("xl/worksheets/sheet2.xml", secondValue is null
                ? $"""<worksheet xmlns="{Spreadsheet}"><dimension ref="A1"/></worksheet>"""
                : Worksheet(secondValue));
            Put("xl/worksheets/sheet3.xml", Worksheet("152.5"));

            void Put(string path, string xml)
            {
                using var writer = new StreamWriter(zip.CreateEntry(path, CompressionLevel.NoCompression).Open(),
                    new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
                writer.Write(xml);
            }
        }
        return stream.ToArray();
    }

    private static string Worksheet(string value) =>
        $"""<worksheet xmlns="{Spreadsheet}"><sheetData><row r="1"><c r="A1"><v>{value}</v></c></row></sheetData></worksheet>""";
}
