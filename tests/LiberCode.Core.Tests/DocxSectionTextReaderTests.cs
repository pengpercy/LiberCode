using System.IO.Compression;
using System.Text;
using LiberCode.Core.Preview;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class DocxSectionTextReaderTests
{
    private const string Word = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
    private const string DocumentPart = "word/document.xml";
    private const string UnusedMediaPart = "word/media/image.png";
    private const int FrozenMediaBytes = 2_500_000;

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FrozenTableHeavyReportReturns5100PlainParagraphsWithOrWithoutUnusedMedia(bool includeMedia)
    {
        var body = new StringBuilder();
        List<string> expected = [];
        for (var group = 1; group <= 100; group++)
        {
            AddParagraph($"page {group}");
            body.Append("<w:tbl>");
            for (var row = 0; row < 10; row++)
            {
                body.Append("<w:tr>");
                for (var column = 0; column < 5; column++)
                {
                    body.Append("<w:tc><w:tcPr><w:tcW w:w=\"1800\"/></w:tcPr>");
                    AddParagraph("report entry");
                    body.Append("</w:tc>");
                }
                body.Append("</w:tr>");
            }
            body.Append("</w:tbl>");
        }

        var package = Package(body.ToString(), includeMedia);
        var before = (byte[])package.Clone();
        var members = LocalArchivePreview.Open("report.zip", package).Entries;
        Assert.InRange(Assert.Single(members, item => item.Path == DocumentPart).Size, 1, 2 * 1024 * 1024);
        if (includeMedia)
            Assert.Equal(FrozenMediaBytes, Assert.Single(members, item => item.Path == UnusedMediaPart).Size);
        else
            Assert.DoesNotContain(members, item => item.Path == UnusedMediaPart);

        var snapshot = DocxSectionTextReader.ReadSnapshot(package, CancellationToken.None);
        Assert.Equal(5100, snapshot.Paragraphs.Count);
        List<string> found = [];
        int? next = 0;
        while (next is { } offset)
        {
            var window = snapshot.PageAt(offset, 256);
            var expectedCount = Math.Min(256, 5100 - offset);
            Assert.Equal(expectedCount, window.Paragraphs.Count);
            Assert.Equal(5100, window.TotalParagraphs);
            Assert.Equal(offset + expectedCount < 5100 ? offset + expectedCount : (int?)null, window.NextParagraph);
            found.AddRange(window.Paragraphs);
            next = window.NextParagraph;
        }

        Assert.Equal(5100, found.Count);
        Assert.Equal(expected, found);
        Assert.Equal("page 100", found[99 * 51]);
        Assert.Equal(5000, found.Count(line => line == "report entry"));
        Assert.Empty(snapshot.PageAt(5100, 256).Paragraphs);

        // The frozen styled shape exceeds the default reader's validated XML
        // event budget, before its independent 4,000-line prefix stage.
        using var original = new MemoryStream(package, writable: false);
        Assert.Throws<InvalidDataException>(() => DocxDocumentPreview.Read(original));
        Assert.Equal(before, package);

        void AddParagraph(string text)
        {
            expected.Add(text);
            body.Append("<w:p><w:pPr><w:spacing w:after=\"120\"/><w:jc w:val=\"left\"/></w:pPr>")
                .Append("<w:r><w:rPr><w:rFonts w:ascii=\"Calibri\"/><w:sz w:val=\"22\"/></w:rPr><w:t>")
                .Append(text).Append("</w:t></w:r></w:p>");
        }
    }

    private static byte[] Package(string body, bool includeMedia)
    {
        using var output = new MemoryStream();
        using (var zip = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true))
        {
            WriteText(zip, DocumentPart, $"<w:document xmlns:w=\"{Word}\"><w:body>{body}</w:body></w:document>");
            WriteText(zip, "_rels/.rels", """
                <Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships"><Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument" Target="word/document.xml"/></Relationships>
                """);
            WriteText(zip, "[Content_Types].xml", """
                <Types><Default Extension="png" ContentType="image/png"/></Types>
                """);
            if (includeMedia)
            {
                // Same ordinary unused payload length as the frozen browser
                // fixture; no document relationship targets this part.
                using var media = zip.CreateEntry(UnusedMediaPart, CompressionLevel.NoCompression).Open();
                media.Write(new byte[FrozenMediaBytes]);
            }
        }
        return output.ToArray();
    }

    private static void WriteText(ZipArchive zip, string path, string text)
    {
        using var member = zip.CreateEntry(path, CompressionLevel.Optimal).Open();
        member.Write(Encoding.UTF8.GetBytes(text));
    }
}
