using System.IO.Compression;
using System.Text;
using LiberCode.Core.Preview;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3OdtPreviewTests
{
    private const string Ns = """
        xmlns:office="urn:oasis:names:tc:opendocument:xmlns:office:1.0" xmlns:style="urn:oasis:names:tc:opendocument:xmlns:style:1.0" xmlns:text="urn:oasis:names:tc:opendocument:xmlns:text:1.0" xmlns:fo="urn:oasis:names:tc:opendocument:xmlns:xsl-fo-compatible:1.0" xmlns:xlink="http://www.w3.org/1999/xlink"
        """;

    [Fact] // T3 FilePreviewPanel.test.ts L405–418 (native behavior/structure counterpart, not DOM).
    public void ReadsOdtTextInlineFootnotesRenderedIndexesAndSeparateNotes()
    {
        var indexes = new[] { "table-of-content", "illustration-index", "table-index", "object-index",
            "user-index", "alphabetical-index", "bibliography" }.Select(name =>
            $"<text:{name}><text:{name}-source><text:index-title-template>Index</text:index-title-template>" +
            "<text:index-entry-template><text:index-entry-text/><text:index-entry-span>: </text:index-entry-span><text:index-entry-page-number/></text:index-entry-template>" +
            $"</text:{name}-source><text:index-body><text:index-title><text:p>Index</text:p></text:index-title><text:p>Field notes: 1</text:p></text:index-body></text:{name}>");
        var body = """
            <text:p>Field notes<text:note text:id="ftn1" text:note-class="footnote"><text:note-citation>1</text:note-citation><text:note-body>
              <text:p>Sourced on site</text:p></text:note-body></text:note> today<text:note text:id="edn1" text:note-class="endnote"><text:note-citation>i</text:note-citation><text:note-body><text:h>Appendix</text:h></text:note-body></text:note></text:p>
            """;
        using var source = Package(Content(body + string.Concat(indexes)));
        var preview = OdtPreviewReader.Read(source);
        Assert.False(preview.Truncated);
        Assert.Equal(18, preview.Blocks.Count);
        Assert.Equal(OdtBlockKind.Paragraph, preview.Blocks[0].Kind);
        Assert.Equal(["Field notes", "1", " today", "i"], preview.Blocks[0].Runs.Select(run => run.Text));
        Assert.Equal([false, true, false, true], preview.Blocks[0].Runs.Select(run => run.Superscript));
        Assert.Equal(Enumerable.Range(0, 7).SelectMany(_ => new[] { "Index", "Field notes: 1" }),
            preview.Blocks.Skip(1).Take(14).Select(Joined));
        Assert.Equal(OdtBlockKind.Divider, preview.Blocks[15].Kind);
        Assert.Empty(preview.Blocks[15].Runs);
        Assert.Equal(["1", "Sourced on site"], preview.Blocks[16].Runs.Select(run => run.Text));
        Assert.Equal(OdtBlockKind.Heading, preview.Blocks[17].Kind);
        Assert.Equal(2, preview.Blocks[17].HeadingLevel);
        Assert.Equal(["i", "Appendix"], preview.Blocks[17].Runs.Select(run => run.Text));
        Assert.All(preview.Blocks.Skip(16), block => Assert.True(block.Runs[0].Superscript));
        Assert.True(source.CanRead);
    }

    [Theory] // T3 FilePreviewPanel.test.ts L419–431 (all eight rejected fixtures).
    [InlineData("<!DOCTYPE x [<!ENTITY external SYSTEM \"file:///forbidden-fixture\">]><x>&external;</x>")]
    [InlineData("<html><body><p title=\"<!--\">x</p><!DOCTYPE x [<!ENTITY e \"boom\">]><b title=\"-->\">&e;</b></body></html>")]
    [InlineData("<html><body><p title=\"<![CDATA[\">x</p><!DOCTYPE x [<!ENTITY e \"boom\">]><b title=\"]]>\">&e;</b></body></html>")]
    [InlineData("<!DOC<!DOCTYPE a>TYPE x [<!EN<!DOCTYPE a>TITY e \"boom\">]><x>&e;</x>")]
    [InlineData("<?test <![CDATA[ ?><!DOCTYPE html [<!ENTITY e \"boom\">]><html><body><pre><![CDATA[x]]></pre></body></html>")]
    [InlineData("<?test <!-- ?><!DOCTYPE html [<!ENTITY e \"boom\">]><html><body><!-- x --></body></html>")]
    [InlineData(":repeated-comment")]
    [InlineData(":repeated-cdata")]
    public void RejectsUnsupportedOrMalformedXmlWithoutExpandingEntities(string xml)
    {
        if (xml is ":repeated-comment" or ":repeated-cdata")
            xml = "<html><body>" + string.Concat(Enumerable.Repeat(xml == ":repeated-comment" ? "<!--" : "<![CDATA[", 80_000)) +
                "</body></html>";
        using var source = Package(xml);
        Assert.Throws<InvalidDataException>(() => OdtPreviewReader.Read(source));
    }

    [Fact] // T3 FilePreviewPanel.test.ts L434–445
    public void SpanExplicitlyTurnsOffInheritedUnderlineAndStrikethrough()
    {
        const string styles = """
            <office:automatic-styles>
              <style:style style:name="P1" style:family="paragraph" style:parent-style-name="Standard"><style:text-properties style:text-line-through-style="solid" style:text-line-through-type="single" style:text-underline-style="solid" style:text-underline-width="auto" style:text-underline-color="font-color"/></style:style>
              <style:style style:name="T1" style:family="text"><style:text-properties style:text-line-through-style="none" style:text-line-through-type="none" style:text-underline-style="none"/></style:style>
            </office:automatic-styles>
            """;
        using var source = Package(Content("""<text:p text:style-name="P1">Underlined <text:span text:style-name="T1">plain</text:span> end</text:p>""", styles));
        var runs = Assert.Single(OdtPreviewReader.Read(source).Blocks).Runs;
        Assert.Equal(["Underlined ", "plain", " end"], runs.Select(run => run.Text));
        Assert.Equal(new bool?[] { true, false, true }, runs.Select(run => run.Style.Underline));
        Assert.Equal(new bool?[] { true, false, true }, runs.Select(run => run.Style.Strikethrough));
    }

    [Fact] // T3 FilePreviewPanel.test.ts L447–457
    public void KeepsCitationInlineAndExplicitNormalWeightAndStyleOnTheNote()
    {
        const string styles = """
            <office:automatic-styles><style:style style:name="P1" style:family="paragraph"><style:text-properties fo:font-weight="normal" fo:font-style="normal"/></style:style></office:automatic-styles>
            """;
        const string body = """
            <text:p>Body<text:note text:id="ftn1" text:note-class="footnote"><text:note-citation>1</text:note-citation><text:note-body><text:p text:style-name="P1">Note</text:p></text:note-body></text:note></text:p>
            """;
        using var source = Package(Content(body, styles));
        var blocks = OdtPreviewReader.Read(source).Blocks;
        Assert.Collection(blocks, heading =>
        {
            Assert.Equal(["Body", "1"], heading.Runs.Select(run => run.Text));
            Assert.False(heading.Runs[0].Superscript);
            Assert.True(heading.Runs[1].Superscript);
        }, divider => Assert.Equal(OdtBlockKind.Divider, divider.Kind), note =>
        {
            Assert.Equal(["1", "Note"], note.Runs.Select(run => run.Text));
            Assert.True(note.Runs[0].Superscript);
            Assert.All(note.Runs, run =>
            {
                Assert.False(run.Style.Bold);
                Assert.False(run.Style.Italic);
            });
        });
    }

    [Fact]
    public void ResolvesInheritedNamedStylesButNeverAnExternalLinkResource()
    {
        var parental = $"""<office:document-styles {Ns}><office:styles><style:style style:name="P1" style:family="paragraph"><style:text-properties fo:font-weight="bold" fo:font-style="italic"/></style:style></office:styles></office:document-styles>""";
        const string child = """
            <office:automatic-styles><style:style style:name="P2" style:family="paragraph" style:parent-style-name="P1"/><style:style style:name="Plain" style:family="text"><style:text-properties fo:font-style="normal"/></style:style></office:automatic-styles>
            """;
        using var source = Package(Content("""
            <text:p text:style-name="P2">Before <text:a xlink:href="https://fixture.invalid/unread" text:style-name="Plain">click</text:a></text:p>
            """, child), parental);
        var runs = Assert.Single(OdtPreviewReader.Read(source).Blocks).Runs;
        Assert.Equal(["Before ", "click"], runs.Select(run => run.Text));
        Assert.Equal(new bool?[] { true, true }, runs.Select(run => run.Style.Bold));
        Assert.Equal(new bool?[] { true, false }, runs.Select(run => run.Style.Italic));
    }

    [Fact]
    public void RejectsADeclaredExternalEntityEvenWithATrueOdtRoot()
    {
        using var source = Package("""<!DOCTYPE office:document-content [<!ENTITY e SYSTEM "file:///forbidden-fixture">]>""" +
            Content("<text:p>&e;</text:p>"));
        Assert.Throws<InvalidDataException>(() => OdtPreviewReader.Read(source));
    }

    [Fact]
    public void LimitsRenderedBlocksAndElidedWhitespaceAndRejectsLargeOrDuplicateXml()
    {
        using var paragraphs = Package(Content(string.Concat(Enumerable.Repeat("<text:p>x</text:p>", OdtPreviewReader.MaximumBlocks + 1))));
        var many = OdtPreviewReader.Read(paragraphs);
        Assert.True(many.Truncated);
        Assert.Equal(OdtPreviewReader.MaximumBlocks, many.Blocks.Count);
        using var spaces = Package(Content("""<text:p>one<text:s text:c="9999999999999999999999"/>two</text:p>"""));
        var compact = OdtPreviewReader.Read(spaces);
        Assert.True(compact.Truncated);
        Assert.True(Joined(Assert.Single(compact.Blocks)).Length < 5000);
        using var large = Package(Content(new string('x', 4 * 1024 * 1024 + 1)));
        Assert.Throws<InvalidDataException>(() => OdtPreviewReader.Read(large));
        using var duplicate = Package(Content(""), extraName: "content.xml");
        Assert.Throws<InvalidDataException>(() => OdtPreviewReader.Read(duplicate));
        using var harmless = Package(Content("<text:p>safe</text:p>"), extraName: "../../ignored-data");
        Assert.Equal("safe", Joined(Assert.Single(OdtPreviewReader.Read(harmless).Blocks)));
    }

    private static string Joined(OdtBlock block) => string.Concat(block.Runs.Select(run => run.Text));
    private static string Content(string body, string styles = "") => $"""
        <office:document-content {Ns}>{styles}<office:body><office:text>{body}</office:text></office:body></office:document-content>
        """;

    private static MemoryStream Package(string content, string? styles = null, string? extraName = null)
    {
        var result = new MemoryStream();
        using (var zip = new ZipArchive(result, ZipArchiveMode.Create, leaveOpen: true))
        {
            Entry("content.xml", content);
            if (styles is not null) Entry("styles.xml", styles);
            if (extraName is not null) Entry(extraName, "ignored");
            void Entry(string name, string value)
            {
                using var target = zip.CreateEntry(name, CompressionLevel.Optimal).Open();
                target.Write(Encoding.UTF8.GetBytes(value));
            }
        }
        result.Position = 0;
        return result;
    }
}
