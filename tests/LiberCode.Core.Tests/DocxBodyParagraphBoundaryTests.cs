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

    [Theory]
    [InlineData(4000, false)]
    [InlineData(4001, true)]
    public void DisplayRunBudgetReturnsTheLastCompleteBodyPrefix(int count, bool truncated)
    {
        using var source = Package(string.Concat(Enumerable.Range(1, count).Select(n => Paragraph($"Paragraph {n:D4}"))) +
            Paragraph("") + "<w:sectPr/>", CompressionLevel.NoCompression);
        var bytes = source.ToArray();
        var preview = DocxDocumentPreview.Read(source);
        Assert.Equal(truncated, preview.HasTruncatedBody);
        Assert.Equal(4000, preview.Lines.Count);
        Assert.Equal("Paragraph 0001", preview.Lines[0].Text);
        Assert.Equal("Paragraph 4000", preview.Lines[^1].Text);
        Assert.Equal(bytes, source.ToArray());
    }

    [Fact]
    public void DisplayRunBudgetStillRejectsBadMarkupAfterTheWholePrefix()
    {
        var many = string.Concat(Enumerable.Range(1, 4001).Select(n => Paragraph($"Run {n:D4}")));
        using var source = Package(many + "<w:p><w:r>", CompressionLevel.NoCompression);
        Assert.Throws<InvalidDataException>(() => DocxDocumentPreview.Read(source));
    }

    [Fact]
    public void DisplayRunBudgetNeverShowsAPartialTable()
    {
        var prefix = string.Concat(Enumerable.Range(1, 3999).Select(n => Paragraph($"Before {n:D4}")));
        var table = "<w:tbl><w:tr><w:tc>" + Paragraph("Leading table cell") + Paragraph("Last table cell") + "</w:tc></w:tr></w:tbl>";
        using var source = Package(prefix + table + Paragraph("After table"), CompressionLevel.NoCompression);
        var preview = DocxDocumentPreview.Read(source);
        Assert.True(preview.HasTruncatedBody);
        Assert.Equal(3999, preview.Lines.Count);
        Assert.Equal("Before 3999", preview.Lines[^1].Text);
        Assert.DoesNotContain(preview.Lines, line => line.Text.Contains("table", StringComparison.Ordinal));
    }

    [Fact]
    public void StillRejectsInvalidXmlAfterTheDisplayLimit()
    {
        using var malformed = Package(Paragraph("Before") + Paragraph(new string('x', 140_000)) + "<w:p><w:r>");
        Assert.Throws<InvalidDataException>(() => DocxDocumentPreview.Read(malformed));
    }

    private static MemoryStream Package(string body, CompressionLevel compression = CompressionLevel.Optimal)
    {
        var output = new MemoryStream();
        using (var zip = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true))
        using (var member = zip.CreateEntry("word/document.xml", compression).Open())
            member.Write(Encoding.UTF8.GetBytes($"<w:document xmlns:w=\"{Word}\"><w:body>{body}</w:body></w:document>"));
        output.Position = 0;
        return output;
    }
}
