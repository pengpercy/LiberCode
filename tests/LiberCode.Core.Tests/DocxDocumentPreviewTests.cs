using System.IO.Compression;
using System.Text;
using LiberCode.Core.Preview;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class DocxDocumentPreviewTests
{
    [Theory]
    [InlineData("ordinary parts")]
    [InlineData("python-docx package")]
    [InlineData("default template styles")]
    public void ReadsOrdinaryWordPackagesWithTheirOwnedTextAndStyles(string template)
    {
        using var source = Package(template);
        var before = source.ToArray();
        var preview = DocxDocumentPreview.Read(source);
        var body = Assert.Single(preview.Lines, line => line.Text == "ordinary body");
        Assert.False(body.Bold);
        Assert.True(Assert.Single(preview.Lines, line => line.Text == "styled body").Bold);

        if (template == "ordinary parts")
        {
            foreach (var role in new[] { "header", "footer", "footnotes", "endnotes", "comments" })
                Assert.Single(preview.Lines, line => line.Text.Contains(role + " retained", StringComparison.Ordinal));
        }

        if (template == "default template styles")
            Assert.True(Assert.Single(preview.Lines, line => line.Text == "styled cell").Bold);
        Assert.Contains("word/document.xml", preview.RetainedParts);
        Assert.Contains("word/styles.xml", preview.RetainedParts);
        Assert.DoesNotContain(preview.RetainedParts, part => part.StartsWith("docProps/", StringComparison.Ordinal));
        Assert.Equal(before, source.ToArray());
    }

    [Fact]
    public void MissingMainDocumentAndCanceledPreviewDoNotPublishAnyRows()
    {
        using var metadataOnly = new MemoryStream();
        using (var zip = new ZipArchive(metadataOnly, ZipArchiveMode.Create, leaveOpen: true))
        using (var member = zip.CreateEntry("docProps/app.xml").Open())
            member.Write("<metadata/>"u8);
        metadataOnly.Position = 0;
        Assert.Throws<InvalidDataException>(() => DocxDocumentPreview.Read(metadataOnly));

        using var legitimate = Package("ordinary parts");
        using var canceled = new CancellationTokenSource();
        canceled.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(() => DocxDocumentPreview.Read(legitimate, canceled.Token));
        Assert.Equal(0L, legitimate.Position);
    }

    private const string Word = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
    private const string DocumentRelationships = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    private const string PackageRelationships = "http://schemas.openxmlformats.org/package/2006/relationships";
    private const string Types = "http://schemas.openxmlformats.org/package/2006/content-types";

    private static MemoryStream Package(string template)
    {
        var ordinary = template == "ordinary parts";
        var python = template == "python-docx package";
        var table = template == "default template styles";
        var notes = ordinary ? """
            <w:r><w:footnoteReference w:id="1"/><w:footnoteReference w:id="1"/>
            <w:endnoteReference w:id="1"/><w:commentReference w:id="1"/></w:r>
            """ : "";
        var grid = table ? """
            <w:tbl><w:tblPr><w:tblStyle w:val="Table99"/></w:tblPr><w:tblGrid><w:gridCol w:w="2000"/></w:tblGrid>
            <w:tr><w:tc><w:p><w:r><w:t>styled cell</w:t></w:r></w:p></w:tc></w:tr></w:tbl>
            """ : "";
        var section = ordinary ? """
            <w:headerReference w:type="default" r:id="header"/><w:footerReference w:type="default" r:id="footer"/>
            """ : "";
        var doc = $"""
            <w:document xmlns:w="{Word}" xmlns:r="{DocumentRelationships}"><w:body>
            <w:p><w:r><w:t>ordinary body</w:t></w:r></w:p>
            <w:p><w:pPr><w:pStyle w:val="HeadingFixture"/></w:pPr><w:r><w:t>styled body</w:t></w:r>{notes}</w:p>
            {grid}<w:sectPr>{section}</w:sectPr></w:body></w:document>
            """;
        var tableStyles = table ? string.Concat(Enumerable.Range(0, 100).Select(i =>
            $"""<w:style w:type="table" w:styleId="Table{i}"><w:rPr><w:b/></w:rPr><w:tblStylePr w:type="wholeTable"><w:rPr><w:b/></w:rPr></w:tblStylePr></w:style>""")) : "";
        var latent = table ? "<w:latentStyles>" + string.Concat(Enumerable.Range(0, 276).Select(i =>
            $"""<w:lsdException w:name="latent {i}" w:semiHidden="0" w:uiPriority="99"/>""")) + "</w:latentStyles>" : "";
        var styles = $"""
            <w:styles xmlns:w="{Word}"><w:docDefaults/>{latent}
            <w:style w:type="paragraph" w:styleId="Normal"/>
            <w:style w:type="paragraph" w:styleId="HeadingFixture"><w:basedOn w:val="Normal"/><w:rPr><w:b/></w:rPr></w:style>
            {tableStyles}</w:styles>
            """;
        Dictionary<string, string> parts = new(StringComparer.Ordinal)
        {
            ["[Content_Types].xml"] = $"""
                <Types xmlns="{Types}"><Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/>
                <Default Extension="xml" ContentType="application/xml"/><Default Extension="jpeg" ContentType="image/jpeg"/>
                <Default Extension="sigs" ContentType="application/vnd.openxmlformats-package.digital-signature-origin"/>
                <Override PartName="/word/document.xml" ContentType="application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml"/>
                </Types>
                """,
            ["_rels/.rels"] = $"<Relationships xmlns=\"{PackageRelationships}\">" +
                Relationship("doc", "officeDocument", "word/document.xml") + (python ?
                    Relationship("metadata", "extended-properties", "docProps/app.xml") : "") + "</Relationships>",
            ["word/document.xml"] = doc,
            ["word/styles.xml"] = styles,
            ["word/_rels/document.xml.rels"] = $"<Relationships xmlns=\"{PackageRelationships}\">" +
                Relationship("styles", "styles", "styles.xml") + (ordinary ?
                    string.Concat(new[] { "header", "footer", "footnotes", "endnotes", "comments" }.Select(role =>
                        Relationship(role, role, role + ".xml"))) : "") +
                    "</Relationships>",
        };
        if (ordinary)
        {
            parts.Add("word/header.xml", Part("hdr", "header retained"));
            parts.Add("word/footer.xml", Part("ftr", "footer retained"));
            parts.Add("word/footnotes.xml", Part("footnotes", "footnotes retained", "footnote"));
            parts.Add("word/endnotes.xml", Part("endnotes", "endnotes retained", "endnote"));
            parts.Add("word/comments.xml", Part("comments", "comments retained", "comment"));
        }
        if (python)
        {
            parts.Add("docProps/app.xml", "<Properties xmlns=\"http://schemas.openxmlformats.org/officeDocument/2006/extended-properties\"/>");
            parts.Add("docProps/core.xml", "<coreProperties xmlns=\"http://schemas.openxmlformats.org/package/2006/metadata/core-properties\"/>");
        }

        var result = new MemoryStream();
        using (var zip = new ZipArchive(result, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, text) in parts)
            {
                using var output = zip.CreateEntry(name).Open();
                output.Write(Encoding.UTF8.GetBytes(text));
            }
            if (python)
            {
                using (var image = zip.CreateEntry("docProps/thumbnail.jpeg").Open())
                    image.Write(new byte[] { 0xFF, 0xD8, 0xFF, 0xE0, 0, 0x10, 0x4A, 0x46, 0x49, 0x46 });
                using var signature = zip.CreateEntry("_xmlsignatures/origin.sigs").Open();
            }
        }
        result.Position = 0;
        return result;

        static string Relationship(string id, string role, string path) =>
            $"<Relationship Id=\"{id}\" Type=\"{DocumentRelationships}/{role}\" Target=\"{path}\"/>";
        static string Part(string root, string line, string? tag = null) => $"<w:{root} xmlns:w=\"{Word}\">" +
            (tag is null ? "" : $"<w:{tag} w:id=\"1\">") + $"<w:p><w:r><w:t>{line}</w:t></w:r></w:p>" +
            (tag is null ? "" : $"</w:{tag}>") + $"</w:{root}>";
    }
}
