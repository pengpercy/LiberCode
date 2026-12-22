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

    private static void AssertSheet(string name, string value, XlsxSheetPreview sheet)
    {
        Assert.Equal(name, sheet.Name);
        Assert.Equal(value, Assert.Single(Assert.Single(sheet.Rows)));
    }

    private static byte[] Package(string? secondValue)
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
                  <sheet name="{First}" sheetId="1" r:id="rId1"/>
                  <sheet name="{Second}" sheetId="2" r:id="rId2"/>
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
            Put("xl/worksheets/sheet1.xml", Worksheet("125"));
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
