using System.IO.Compression;
using System.Text;
using LiberCode.Core.Preview;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3OdpPreviewTests
{
    private const string Namespaces = """xmlns:office="urn:oasis:names:tc:opendocument:xmlns:office:1.0" xmlns:text="urn:oasis:names:tc:opendocument:xmlns:text:1.0" xmlns:draw="urn:oasis:names:tc:opendocument:xmlns:drawing:1.0" xmlns:presentation="urn:oasis:names:tc:opendocument:xmlns:presentation:1.0" """;

    // T3 apps/web/src/components/files/FilePreviewPanel.test.ts:386–403 at 15a3ce8.
    // Our model carries inert paragraphs where the browser fixture expects one <p>.
    [Fact]
    public void LeavesOutObjectsOnLayersHiddenOnScreen()
    {
        using var archive = Pack(
            ("styles.xml", LayerStyles()),
            ("content.xml", Content(Page("page1",
                Frame("layout", "Visible slide text") + Frame("Draft", "Draft note") +
                Frame("HandoutLayer", "Printed handout only")))));
        var page = Assert.Single(OdpPreviewReader.Read(archive).Pages);
        Assert.Equal("page1", page.Title);
        Assert.Equal(new[] { "Visible slide text" }, page.Paragraphs);
    }

    [Fact]
    public void KeepsPageAndTextOrderButNeverFollowsLinksOrHiddenGroupChildren()
    {
        var visible = """
            <draw:g><draw:frame><draw:text-box><text:p>First &amp; <text:span>文</text:span><text:s text:c="2"/><text:a href="https://example.invalid/never-fetch">link text</text:a></text:p><text:p>Second</text:p></draw:text-box></draw:frame></draw:g>
            <draw:g draw:layer="Draft"><draw:frame><draw:text-box><text:p>NESTED HIDDEN</text:p></draw:text-box></draw:frame></draw:g>
            <presentation:notes><draw:frame><draw:text-box><text:p>Speaker only</text:p></draw:text-box></draw:frame></presentation:notes>
            <draw:image href="https://example.invalid/no-image"/>
            """;
        using var archive = Pack(("styles.xml", LayerStyles()),
            ("content.xml", Content(Page("Slide A", visible) + Page("Slide B", Frame("layout", "Next 🚀")))),
            ("Pictures/local.dat", "ignored"));
        var pages = OdpPreviewReader.Read(archive).Pages;
        Assert.Collection(pages,
            page =>
            {
                Assert.Equal("Slide A", page.Title);
                Assert.Equal(new[] { "First & 文  link text", "Second" }, page.Paragraphs);
            },
            page =>
            {
                Assert.Equal("Slide B", page.Title);
                Assert.Equal("Next 🚀", Assert.Single(page.Paragraphs));
            });
    }

    [Theory]
    [InlineData("content.xml")]
    [InlineData("styles.xml")]
    public void RefusesAmbiguousDuplicateParts(string duplicate)
    {
        var content = Content(Page("Title", Frame("layout", "visible")));
        using var archive = Pack(("content.xml", content), ("styles.xml", LayerStyles()),
            (duplicate, duplicate == "content.xml" ? content : LayerStyles()));
        Assert.Throws<InvalidDataException>(() => OdpPreviewReader.Read(archive));
    }

    [Fact]
    public void RefusesMalformedStyleMetadataAndOversizedOrActiveXml()
    {
        const string dtd = """<!DOCTYPE x [<!ENTITY notAllowed "forbidden">]>""";
        using var malformedStyles = Pack(("content.xml", Content(Page("Title", Frame("layout", "visible")))),
            ("styles.xml", dtd + LayerStyles()));
        Assert.Throws<InvalidDataException>(() => OdpPreviewReader.Read(malformedStyles));
        using var large = Pack(("content.xml", new string('a', OdpPreviewReader.MaximumPartBytes + 1)));
        Assert.Throws<InvalidDataException>(() => OdpPreviewReader.Read(large));
        var nested = string.Concat(Enumerable.Repeat("<draw:g>", 80)) + Frame("layout", "too deep") +
            string.Concat(Enumerable.Repeat("</draw:g>", 80));
        using var deeplyNested = Pack(("content.xml", Content(Page("Title", nested))));
        Assert.Throws<InvalidDataException>(() => OdpPreviewReader.Read(deeplyNested));
        using var tooMany = Pack(("content.xml", Content(string.Concat(
            Enumerable.Repeat(Page("extra", ""), OdpPreviewReader.MaximumPages + 1)))));
        Assert.Throws<InvalidDataException>(() => OdpPreviewReader.Read(tooMany));
        using var malformedDirectory = Pack(("content.xml", Content(Page("Title", ""))));
        malformedDirectory.Position = malformedDirectory.Length - 12;
        malformedDirectory.WriteByte(2); // Falsely claim another central directory entry.
        Assert.Throws<InvalidDataException>(() => OdpPreviewReader.Read(malformedDirectory));
    }

    private static string LayerStyles() => $"""
        <office:document-styles {Namespaces}><office:styles/><office:master-styles><draw:layer-set>
        <draw:layer draw:name="layout"/><draw:layer draw:name="Draft" draw:display="none"/>
        <draw:layer draw:name="HandoutLayer" draw:display="printer"/>
        </draw:layer-set></office:master-styles></office:document-styles>
        """;

    private static string Content(string pages) => $"""
        <office:document-content {Namespaces}><office:body><office:presentation>{pages}</office:presentation></office:body></office:document-content>
        """;

    private static string Page(string name, string body) => $"""<draw:page draw:name="{name}">{body}</draw:page>""";

    private static string Frame(string layer, string body) =>
        $"""<draw:frame draw:layer="{layer}"><draw:text-box><text:p>{body}</text:p></draw:text-box></draw:frame>""";

    private static MemoryStream Pack(params (string Name, string Text)[] parts)
    {
        var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, text) in parts)
            {
                using var writer = new StreamWriter(zip.CreateEntry(name).Open(), new UTF8Encoding(false));
                writer.Write(text);
            }
        }
        stream.Position = 0;
        return stream;
    }
}
