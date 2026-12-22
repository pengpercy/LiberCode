using System.IO.Compression;
using System.Text;
using LiberCode.Core.Preview;
using Xunit;
using Xunit.Abstractions;

namespace LiberCode.Core.Tests;

public sealed class XlsxLiteralSheetPartTests(ITestOutputHelper log)
{
    private const string Spreadsheet = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    private const string DocumentRelationships = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    private const string PackageRelationships = "http://schemas.openxmlformats.org/package/2006/relationships";

    [Fact]
    public void ReadsCachedCellFromExactLiteralWorksheetMember()
    {
        // Frozen officeArchive.test.ts:183 -- literal ZIP member, not an
        // escaped/decoded URL, no extraction or formula evaluation.
        var numeric = XlsxPreviewReader.Read(Package("worksheets/sheet1.xml", "xl/worksheets/sheet1.xml"));
        Assert.Equal("Sample", numeric.Name);
        Assert.Equal("42", Assert.Single(Assert.Single(numeric.Rows)));
        Assert.False(numeric.Truncated);

        var snapshot = Package("worksheets/sheet 1.xml", "xl/worksheets/sheet 1.xml");
        var original = snapshot.ToArray();
        var archive = LocalArchivePreview.Open("workbook.zip", snapshot);
        Assert.Single(archive.Entries, entry => entry.Path == "xl/worksheets/sheet 1.xml" && !entry.Directory);
        Assert.DoesNotContain(archive.Entries, entry => entry.Path == "xl/worksheets/sheet1.xml");
        log.WriteLine("native XLSX literal sheet preflight: ordinary numeric sheet reads 42; verified archive contains the exact spaced member only");

        XlsxPreviewReader.Workbook? workbook = null;
        var failure = Record.Exception(() => { workbook = XlsxPreviewReader.Open(snapshot); });
        if (failure is InvalidDataException)
            log.WriteLine("native XLSX literal sheet old outcome: the exact verified worksheet member is rejected by the native reader");
        Assert.True(failure is null && workbook is not null,
            "native XLSX literal sheet red: internal worksheet target sheet 1.xml must resolve to the exact ZIP member");
        var result = workbook!.ReadFirst();
        Assert.Equal("Sample", result.Name);
        Assert.Equal("42", Assert.Single(Assert.Single(result.Rows)));
        Assert.False(result.Truncated);
        var choice = Assert.Single(workbook.Choices);
        Assert.Equal("Sample", choice.Name);
        Assert.Equal("42", Assert.Single(Assert.Single(workbook.ReadSheet(choice).Rows)));
        Assert.Equal(original, snapshot);
    }

    [Theory]
    [InlineData("worksheets/sheet%201.xml", "xl/worksheets/sheet 1.xml", "Internal")]
    [InlineData("worksheets/../worksheets/sheet 1.xml", "xl/worksheets/sheet 1.xml", "Internal")]
    [InlineData("worksheets/sheet  1.xml", "xl/worksheets/sheet  1.xml", "Internal")]
    [InlineData("worksheets/sheet 1.xml", "xl/worksheets/sheet 1.xml", "External")]
    [InlineData("worksheets/sheet 1.xml", "xl/worksheets/sheet1.xml", "Internal")]
    [InlineData("worksheets/sheet 1234567890.xml", "xl/worksheets/sheet 1234567890.xml", "Internal")]
    [InlineData("worksheets/sheet .xml", "xl/worksheets/sheet .xml", "Internal")]
    public void DoesNotDecodeNormalizeExpandOrSubstituteRelationshipMember(string target, string member, string targetMode)
    {
        var bytes = Package(target, member, targetMode);
        var archive = LocalArchivePreview.Open("workbook.zip", bytes);
        Assert.Single(archive.Entries, entry => entry.Path == member && !entry.Directory);
        Assert.Throws<InvalidDataException>(() => XlsxPreviewReader.Read(bytes));
    }

    private static byte[] Package(string target, string member, string targetMode = "Internal")
    {
        using var output = new MemoryStream();
        using (var zip = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true))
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
                  <Relationship Id="officeDocument" Type="{DocumentRelationships}/officeDocument" Target="xl/workbook.xml"/>
                </Relationships>
                """);
            Put("xl/workbook.xml", $"""
                <workbook xmlns="{Spreadsheet}" xmlns:r="{DocumentRelationships}">
                  <sheets><sheet name="Sample" sheetId="1" r:id="sheet"/></sheets>
                </workbook>
                """);
            Put("xl/_rels/workbook.xml.rels", $"""
                <Relationships xmlns="{PackageRelationships}">
                  <Relationship Id="sheet" Type="{DocumentRelationships}/worksheet" Target="{target}" TargetMode="{targetMode}"/>
                </Relationships>
                """);
            Put(member, $"""
                <worksheet xmlns="{Spreadsheet}">
                  <sheetData><row r="1"><c r="A1"><v>42</v></c></row></sheetData>
                </worksheet>
                """);

            void Put(string path, string content)
            {
                using var writer = new StreamWriter(zip.CreateEntry(path, CompressionLevel.NoCompression).Open(),
                    new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
                writer.Write(content);
            }
        }
        return output.ToArray();
    }
}
