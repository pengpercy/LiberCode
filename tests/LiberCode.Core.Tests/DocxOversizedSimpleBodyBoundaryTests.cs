using System.IO.Compression;
using System.Text;
using LiberCode.Core.Preview;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class DocxOversizedSimpleBodyBoundaryTests
{
    private const string Word = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
    private const string Head = "<w:document xmlns:w=\"" + Word + "\"><w:body>";
    private const string Tail = "</w:body></w:document>";
    private const string Plain = "<w:p><w:r><w:t>x</w:t></w:r></w:p>";
    private const string Section = "<w:sectPr><w:pgSz w:w=\"16838\" w:h=\"11906\" w:orient=\"landscape\"/><w:pgMar w:top=\"1440\" w:left=\"1440\" w:bottom=\"1440\" w:right=\"1440\"/></w:sectPr>";

    [Fact]
    public void ExactCompletePrefixDoesNotIncludeAnyDiscardedTail()
    {
        using var source = Package(member =>
        {
            Write(member, Head);
            for (var n = 1; n <= 4001; n++) Write(member, Paragraph($"Paragraph {n:D4}"));
            Repeat(member, Plain, 70_000);
            Write(member, Paragraph("Omitted tail sentinel") + Section + Tail);
        });
        var before = source.ToArray();
        var result = DocxDocumentPreview.Read(source);
        Assert.Equal(4000, result.Lines.Count);
        Assert.Equal("Paragraph 0001", result.Lines[0].Text);
        Assert.Equal("Paragraph 4000", result.Lines[^1].Text);
        Assert.True(result.HasTruncatedBody);
        Assert.Equal(new[] { "word/document.xml" }, result.RetainedParts);
        Assert.Empty(result.EmbeddedPngs);
        Assert.Equal(before, source.ToArray());
    }

    [Fact]
    public void TotalTextBudgetStopsAtCompleteParagraphBeforeFurtherValidTail()
    {
        using var source = Package(member =>
        {
            Write(member, Head + Paragraph(new string('a', 100_000)) + Paragraph(new string('b', 100_000)));
            Repeat(member, Paragraph(new string('c', 100_000)), 21);
            Write(member, Tail);
        });
        var result = DocxDocumentPreview.Read(source);
        Assert.True(result.HasTruncatedBody);
        Assert.Equal(new string('a', 100_000), Assert.Single(result.Lines).Text);
    }

    [Theory]
    [InlineData("malformed")]
    [InlineData("unknown")]
    [InlineData("active")]
    [InlineData("nested")]
    [InlineData("attribute")]
    [InlineData("duplicate-body")]
    [InlineData("duplicate-section")]
    [InlineData("paragraph-after-section")]
    [InlineData("section-reference")]
    [InlineData("section-attribute")]
    [InlineData("section-nonnumeric")]
    [InlineData("section-duplicate-size")]
    [InlineData("trailing-markup")]
    [InlineData("trailing-comment")]
    [InlineData("extra-run")]
    [InlineData("extra-part")]
    [InlineData("doctype")]
    [InlineData("root-extra-namespace")]
    [InlineData("wrong-namespace")]
    [InlineData("oversized-paragraph")]
    public void NeverShowsPrefixWhenAnyBoundedTailOrPackageIsUnsupported(string kind)
    {
        using var source = Package(member =>
        {
            Write(member, kind switch
            {
                "doctype" => "<!DOCTYPE w:document [<!ENTITY x 'not allowed'>]>" + Head,
                "root-extra-namespace" => Head.Replace("><w:body>", " xmlns:r=\"urn:unsupported\"><w:body>"),
                "wrong-namespace" => Head.Replace(Word, "urn:not-word"),
                _ => Head
            });
            Repeat(member, Plain, 70_000); // 2.38MB and beyond the 4000 retained rows.
            Write(member, kind switch
            {
                "malformed" => "<w:p><w:r>",
                "unknown" => "<w:tbl/>" + Tail,
                "active" => "<w:p><w:hyperlink><w:r><w:t>not a link</w:t></w:r></w:hyperlink></w:p>" + Tail,
                "nested" => "<w:p><w:r><w:t><w:t>x</w:t></w:t></w:r></w:p>" + Tail,
                "attribute" => "<w:p w:id=\"x\"><w:r><w:t>x</w:t></w:r></w:p>" + Tail,
                "duplicate-body" => "</w:body><w:body></w:body></w:document>",
                "duplicate-section" => Section + Section + Tail,
                "paragraph-after-section" => Section + Plain + Tail,
                "section-reference" => "<w:sectPr><w:headerReference w:id=\"x\"/></w:sectPr>" + Tail,
                "section-attribute" => Section.Replace("w:h=\"11906\"", "w:h=\"11906\" w:unknown=\"x\"") + Tail,
                "section-nonnumeric" => Section.Replace("16838", "NaN") + Tail,
                "section-duplicate-size" => Section.Replace("<w:pgMar", "<w:pgSz w:w=\"1\" w:h=\"1\"/><w:pgMar") + Tail,
                "trailing-markup" => Tail + "<w:document/>",
                "trailing-comment" => Tail + "<!-- hidden tail -->",
                "extra-run" => "<w:p><w:r><w:t>x</w:t></w:r><w:r><w:t>y</w:t></w:r></w:p>" + Tail,
                "oversized-paragraph" => Paragraph(new string('z', 128 * 1024 + 1)) + Tail,
                _ => Tail
            });
        }, extraPart: kind == "extra-part");
        var original = source.ToArray();
        Assert.Throws<InvalidDataException>(() => DocxDocumentPreview.Read(source));
        Assert.Equal(original, source.ToArray());
    }

    [Theory]
    [InlineData("paragraphs")]
    [InlineData("nodes")]
    [InlineData("bytes")]
    public void EveryWholeBodyBudgetStillAppliesAfterTheVisiblePrefixIsFull(string kind)
    {
        using var source = Package(member =>
        {
            Write(member, Head);
            if (kind == "paragraphs") Repeat(member, Plain, 200_001);
            else if (kind == "nodes") Repeat(member, "<w:p> <w:r> <w:t>x</w:t></w:r></w:p>", 200_000);
            else Repeat(member, Plain, 220_000);
            Write(member, Tail);
        });
        Assert.Throws<InvalidDataException>(() => DocxDocumentPreview.Read(source));
    }

    [Fact]
    public void CancellationIsNotSwallowedByOversizedBodyFallback()
    {
        using var source = Package(member =>
        {
            Write(member, Head);
            Repeat(member, Plain, 70_000);
            Write(member, Tail);
        });
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(() => DocxDocumentPreview.Read(source, cancellation.Token));
    }

    private static string Paragraph(string text) => "<w:p><w:r><w:t>" + text + "</w:t></w:r></w:p>";
    private static void Write(Stream member, string text) => member.Write(Encoding.UTF8.GetBytes(text));
    private static void Repeat(Stream member, string text, int count)
    {
        var bytes = Encoding.UTF8.GetBytes(text);
        for (var n = 0; n < count; n++) member.Write(bytes);
    }

    private static MemoryStream Package(Action<Stream> write, bool extraPart = false)
    {
        var output = new MemoryStream();
        using (var zip = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true))
        {
            using (var doc = zip.CreateEntry("word/document.xml", CompressionLevel.Optimal).Open()) write(doc);
            if (extraPart)
                using (var other = zip.CreateEntry("word/_rels/document.xml.rels").Open()) Write(other, "<Relationships/>");
        }
        output.Position = 0;
        return output;
    }
}
