using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using LiberCode.Core.Preview;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3OdsPreviewTests
{
    private const string Namespaces =
        """xmlns:office="urn:oasis:names:tc:opendocument:xmlns:office:1.0" xmlns:table="urn:oasis:names:tc:opendocument:xmlns:table:1.0" xmlns:text="urn:oasis:names:tc:opendocument:xmlns:text:1.0" xmlns:xlink="http://www.w3.org/1999/xlink" """;
    private const string Start = "<office:document-content " + Namespaces + "><office:body><office:spreadsheet>";
    private const string End = "</office:spreadsheet></office:body></office:document-content>";

    [Fact] // Frozen T3 apps/web/src/components/files/FilePreviewPanel.test.ts:357–370
    public void BoundsRepeatedOpenDocumentSpreadsheetCellsAndKeepsSheetNamesAndValues()
    {
        using var archive = Package(Start +
            """<table:table table:name="Budget"><table:table-row table:number-rows-repeated="999999999"><table:table-cell table:number-columns-repeated="999999999"><text:p>Research &amp; design</text:p></table:table-cell></table:table-row></table:table>""" + End);
        var result = OdsPreviewReader.Read(archive);
        var sheet = Assert.Single(result.Sheets);
        Assert.Equal("Budget", sheet.Name);
        Assert.True(sheet.Truncated);
        Assert.True(result.Truncated);
        Assert.Equal(500, sheet.Rows.Count);
        Assert.All(sheet.Rows, row =>
        {
            Assert.Equal(50, row.Count);
            Assert.All(row, value => Assert.Equal("Research & design", value));
        });
        Assert.True(archive.CanRead);
    }

    [Fact]
    public void ShowsCachedScalarsAndParagraphTextWithoutInterpretingFormulaOrLinks()
    {
        var worksheet = """
            <table:table table:name="Research &amp; Ops">
              <table:table-header-rows><table:table-row>
                <table:table-cell table:formula="of:=SOMETHING_UNAVAILABLE()" office:value-type="float" office:value="7.25"/>
                <table:table-cell table:formula="of:=2+2"/>
                <table:table-cell><text:p>One <text:span>plain</text:span><text:s text:c="2"/><text:a xlink:href="https://fixture.invalid/inert">label</text:a><text:line-break/>next</text:p><text:p>second</text:p></table:table-cell>
                <table:covered-table-cell><text:p>invisible covered content</text:p></table:covered-table-cell>
              </table:table-row></table:table-header-rows>
              <table:table-row-group><table:table-row><table:table-cell office:value-type="boolean" office:boolean-value="true"/></table:table-row></table:table-row-group>
            </table:table>
            """;
        using var archive = Package(Start + worksheet + End);
        var result = OdsPreviewReader.Read(archive);
        var sheet = Assert.Single(result.Sheets);
        Assert.Equal("Research & Ops", sheet.Name);
        Assert.False(result.Truncated);
        Assert.Equal(["7.25", "", "One plain  label\nnext\nsecond", ""], sheet.Rows[0]);
        Assert.Equal(["true"], sheet.Rows[1]);
    }

    [Fact]
    public void BoundsSheetCountCellTextAndTextBudgetIndependently()
    {
        var source = Start + string.Concat(Enumerable.Range(0, OdsPreviewReader.MaximumSheets + 1)
            .Select(i => "<table:table table:name=\"" + i + "\"><table:table-row><table:table-cell><text:p>" +
                new string('x', OdsPreviewReader.MaximumCellCharacters + 1) +
                "</text:p></table:table-cell></table:table-row></table:table>")) + End;
        using var archive = Package(source);
        var result = OdsPreviewReader.Read(archive);
        Assert.Equal(OdsPreviewReader.MaximumSheets, result.Sheets.Count);
        Assert.True(result.Truncated);
        Assert.All(result.Sheets, sheet =>
        {
            Assert.True(sheet.Truncated);
            Assert.Equal(OdsPreviewReader.MaximumCellCharacters, sheet.Rows[0][0].Length);
        });

        using var repeats = Package(Start +
            """<table:table table:name="cap"><table:table-row table:number-rows-repeated="500"><table:table-cell table:number-columns-repeated="50"><text:p>""" +
            new string('x', OdsPreviewReader.MaximumCellCharacters) +
            "</text:p></table:table-cell></table:table-row><table:table-row><table:table-cell><text:p>later</text:p></table:table-cell></table:table-row></table:table>" + End);
        var limited = Assert.Single(OdsPreviewReader.Read(repeats).Sheets);
        Assert.True(limited.Truncated);
        Assert.InRange(limited.Rows.Count, 1, OdsPreviewReader.MaximumRows - 1);
        Assert.True(limited.Rows.Sum(row => row.Sum(cell => cell.Length)) <= OdsPreviewReader.MaximumPreviewCharacters);
        Assert.DoesNotContain(limited.Rows.SelectMany(row => row), value => value == "later");
    }

    [Theory]
    [InlineData("<!DOCTYPE office:document-content [<!ENTITY external SYSTEM 'file:///forbidden-test-content'>]>")]
    [InlineData("<!DOCTYPE office:document-content [<!ENTITY external 'not spreadsheet data'>]>")]
    public void RejectsDtdBeforeAnyEntityCouldResolve(string documentType)
    {
        using var archive = Package(documentType + Start +
            "<table:table><table:table-row><table:table-cell><text:p>&external;</text:p></table:table-cell></table:table-row></table:table>" + End);
        Assert.Throws<InvalidDataException>(() => OdsPreviewReader.Read(archive));
    }

    [Fact]
    public void RejectsOversizedDecodedXmlDuplicateContentOrForgedZipEntryCount()
    {
        using var oversized = Package(Start + new string(' ', OdsPreviewReader.MaximumContentBytes) + End);
        Assert.Throws<InvalidDataException>(() => OdsPreviewReader.Read(oversized));
        using var duplicate = Package(Start + End, "content.xml");
        Assert.Throws<InvalidDataException>(() => OdsPreviewReader.Read(duplicate));

        using var multiple = Package(Start + End, "unneeded.xml");
        var tampered = multiple.ToArray();
        BinaryPrimitives.WriteUInt16LittleEndian(tampered.AsSpan(tampered.Length - 22 + 8), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(tampered.AsSpan(tampered.Length - 22 + 10), 1);
        using var forged = new MemoryStream(tampered);
        Assert.Throws<InvalidDataException>(() => OdsPreviewReader.Read(forged));
    }

    [Fact]
    public void RejectsForeignXmlShapeAndExcessiveMarkupDepth()
    {
        using var foreign = Package("<root/>");
        Assert.Throws<InvalidDataException>(() => OdsPreviewReader.Read(foreign));
        using var deep = Package(Start + string.Concat(Enumerable.Repeat("<office:a>", 70)) +
            string.Concat(Enumerable.Repeat("</office:a>", 70)) + End);
        Assert.Throws<InvalidDataException>(() => OdsPreviewReader.Read(deep));
    }

    [Fact]
    public void MalformedZipAndCancellationDoNotProducePartialWorkbooks()
    {
        using var malformed = new MemoryStream(new byte[128]);
        Assert.Throws<InvalidDataException>(() => OdsPreviewReader.Read(malformed));
        using var valid = Package(Start + End, "../../irrelevant-entry");
        Assert.Empty(OdsPreviewReader.Read(valid).Sheets); // only content.xml was used, no path extraction.
        using var canceled = new CancellationTokenSource();
        canceled.Cancel();
        Assert.Throws<OperationCanceledException>(() => OdsPreviewReader.Read(valid, canceled.Token));
    }

    private static MemoryStream Package(string xml, string? extra = null)
    {
        var memory = new MemoryStream();
        using (var zip = new ZipArchive(memory, ZipArchiveMode.Create, leaveOpen: true))
        {
            Write("content.xml", xml);
            if (extra is not null) Write(extra, "ignored");
            void Write(string name, string value)
            {
                using var content = zip.CreateEntry(name, CompressionLevel.Optimal).Open();
                content.Write(Encoding.UTF8.GetBytes(value));
            }
        }
        memory.Position = 0;
        return memory;
    }
}
