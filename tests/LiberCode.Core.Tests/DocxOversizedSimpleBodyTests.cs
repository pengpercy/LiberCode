using System.IO.Compression;
using System.Text;
using LiberCode.Core.Preview;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class DocxOversizedSimpleBodyTests
{
    private const string Part = "word/document.xml";
    private const string Word = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
    private const string Head = "<w:document xmlns:w=\"" + Word + "\"><w:body>";
    private const string Paragraph = "<w:p><w:r><w:t>x</w:t></w:r></w:p>";
    private const string Tail = "<w:sectPr><w:pgSz w:w=\"16838\" w:h=\"11906\" w:orient=\"landscape\"/><w:pgMar w:top=\"1440\" w:left=\"1440\" w:bottom=\"1440\" w:right=\"1440\"/></w:sectPr></w:body></w:document>";
    private const int Count = 200_000;

    [Fact]
    public void FrozenOversizedParagraphDocumentStillDisplaysBoundedCompletePrefix()
    {
        // Same literal XML body and final section as the frozen ordinary
        // paragraphs vector. Generate compressed bytes locally in memory.
        using var source = Package();
        var original = source.ToArray();
        var archive = LocalArchivePreview.Open("document.zip", original);
        var expectedLength = Head.Length + Paragraph.Length * Count + Tail.Length;
        Assert.InRange(expectedLength, 2 * 1024 * 1024 + 1, 7 * 1024 * 1024);
        var member = Assert.Single(archive.Entries);
        Assert.Equal(Part, member.Path);
        Assert.Equal(expectedLength, member.Size);
        Assert.Equal(LocalArchiveEntryResult.Available, archive.ReadEntry(Part, out var xml));
        Assert.Equal(expectedLength, xml.Length);
        Assert.True(xml.Span[..Head.Length].SequenceEqual(Encoding.ASCII.GetBytes(Head)));
        Assert.True(xml.Span[^Tail.Length..].SequenceEqual(Encoding.ASCII.GetBytes(Tail)));

        // Prove all 200,000 exact paragraphs, not only the first and last.
        var row = Encoding.ASCII.GetBytes(Paragraph);
        for (var i = 0; i < Count; i++)
            if (!xml.Span.Slice(Head.Length + i * row.Length, row.Length).SequenceEqual(row))
                throw new InvalidDataException("Oversized DOCX fixture differs from frozen paragraph body.");

        DocxDocumentPreview? preview = null;
        string? rejection = null;
        try { preview = DocxDocumentPreview.Read(source); }
        catch (InvalidDataException error) { rejection = error.Message; }
        Assert.Equal(original, source.ToArray());
        Assert.True(preview is not null,
            "native DOCX oversized body red: validated exact 200000-paragraph archive must display a bounded complete prefix; prior reader rejected: " + rejection);
        Assert.True(preview!.HasTruncatedBody);
        Assert.Equal(4000, preview.Lines.Count);
        Assert.All(preview.Lines, line => Assert.Equal("x", line.Text));
        Assert.Empty(preview.EmbeddedPngs);
    }

    private static MemoryStream Package()
    {
        var output = new MemoryStream();
        using (var zip = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true))
        using (var member = zip.CreateEntry(Part, CompressionLevel.Optimal).Open())
        {
            member.Write(Encoding.ASCII.GetBytes(Head));
            var row = Encoding.ASCII.GetBytes(Paragraph);
            for (var i = 0; i < Count; i++) member.Write(row);
            member.Write(Encoding.ASCII.GetBytes(Tail));
        }
        output.Position = 0;
        return output;
    }
}
