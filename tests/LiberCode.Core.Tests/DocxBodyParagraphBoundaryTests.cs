using System.IO.Compression;
using System.Text;
using LiberCode.Core.Preview;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class DocxBodyParagraphBoundaryTests
{
    private const string Word = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
    private static string Paragraph(params string[] texts) =>
        "<w:p>" + string.Concat(texts.Select(text => "<w:r><w:t>" + text + "</w:t></w:r>")) + "</w:p>";

    [Fact]
    public void StopsAtCompleteBodyBoundaryBeforeOversizedParagraph()
    {
        using var source = Package(Paragraph("Kept") + Paragraph(new string('x', 140_000)) + Paragraph("Not reached"));
        var before = source.ToArray();
        var preview = DocxDocumentPreview.Read(source);
        Assert.True(preview.HasTruncatedBody);
        Assert.Equal("Kept", Assert.Single(preview.Lines).Text);
        Assert.Equal(before, source.ToArray());
    }

    [Theory]
    [InlineData(65536, false)]
    [InlineData(65537, true)]
    public void AppliesOneUtf16LimitAcrossAllRunsAndOmitsWholeTable(int second, bool omitted)
    {
        var nested = "<w:tbl><w:tr><w:tc>" + Paragraph("Table heading") +
            Paragraph(new string('x', 65536), new string('y', second)) + "</w:tc></w:tr></w:tbl>";
        using var source = Package(Paragraph("Before table") + nested + Paragraph("After table"));
        var preview = DocxDocumentPreview.Read(source);
        Assert.Equal(omitted, preview.HasTruncatedBody);
        if (omitted) Assert.Equal("Before table", Assert.Single(preview.Lines).Text);
        else Assert.Equal("After table", preview.Lines[^1].Text);
    }

    [Fact]
    public void StillRejectsInvalidXmlAfterTheDisplayLimit()
    {
        using var malformed = Package(Paragraph("Before") + Paragraph(new string('x', 140_000)) + "<w:p><w:r>");
        Assert.Throws<InvalidDataException>(() => DocxDocumentPreview.Read(malformed));
    }

    private static MemoryStream Package(string body)
    {
        var output = new MemoryStream();
        using (var zip = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true))
        using (var member = zip.CreateEntry("word/document.xml").Open())
            member.Write(Encoding.UTF8.GetBytes($"<w:document xmlns:w=\"{Word}\"><w:body>{body}</w:body></w:document>"));
        output.Position = 0;
        return output;
    }
}
