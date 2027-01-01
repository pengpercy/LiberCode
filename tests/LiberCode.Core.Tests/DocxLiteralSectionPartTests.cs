using System.IO.Compression;
using System.Text;
using LiberCode.Core.Preview;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class DocxLiteralSectionPartTests
{
    private const string Word = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
    private const string PackageRelationships = "http://schemas.openxmlformats.org/package/2006/relationships";
    private const string DocumentRelationships = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";

    [Theory]
    [InlineData("header 1.xml")]
    [InlineData("/word/header 1.xml")]
    [InlineData("%2E%2E/word/header 1.xml")]
    public void KeepsExactLiteralZipHeaderAcrossThreeFrozenTargets(string target)
    {
        using var package = Package(target);
        var bytes = package.ToArray();
        var read = DocxDocumentPreview.Read(package);
        Assert.Equal(["Body text", "Header text"], read.Lines.Select(x => x.Text));
        Assert.Contains("word/header 1.xml", read.RetainedParts);
        Assert.False(read.HasTruncatedBody);
        Assert.False(read.HasOmittedEmbeddedImages);
        Assert.Equal(bytes, package.ToArray());
    }

    [Theory]
    [InlineData("header%201.xml", false)]
    [InlineData("word/header 1.xml", false)]
    [InlineData("%2E%2E/%2E%2E/word/header 1.xml", false)]
    [InlineData("//word/header 1.xml", false)]
    [InlineData("header 1.xml", true)]
    public void IgnoresOtherTargetsWithoutGrantingPackageAccess(string target, bool external)
    {
        using var package = Package(target, external);
        var read = DocxDocumentPreview.Read(package);
        Assert.Equal("Body text", Assert.Single(read.Lines).Text);
        Assert.DoesNotContain("word/header 1.xml", read.RetainedParts);
    }

    // Frozen :136 intentionally tightens this one former safe-ignore case
    // to whole-preview rejection. All five unrelated ignore vectors above
    // and the three admitted literal header aliases remain unchanged.
    [Theory]
    [InlineData("%2E%2E/word/document.xml")]
    [InlineData("%2e%2e/word/document.xml")]
    public void RejectsHeaderAliasOfMainBodyRatherThanSilentlyIgnoringIt(string target)
    {
        using var package = Package(target);
        var bytes = package.ToArray();
        var error = Assert.Throws<InvalidDataException>(() => DocxDocumentPreview.Read(package));
        Assert.Equal("Word header relationship aliases the document body part.", error.Message);
        Assert.Equal(bytes, package.ToArray());
    }

    private static MemoryStream Package(string target, bool external = false)
    {
        var data = new MemoryStream();
        using (var zip = new ZipArchive(data, ZipArchiveMode.Create, leaveOpen: true))
        {
            Put("word/document.xml", $"""
                <w:document xmlns:w="{Word}" xmlns:r="{DocumentRelationships}"><w:body>
                <w:p><w:r><w:t>Body text</w:t></w:r></w:p>
                <w:sectPr><w:headerReference w:type="default" r:id="hdr"/></w:sectPr>
                </w:body></w:document>
                """);
            Put("word/_rels/document.xml.rels", $"""
                <Relationships xmlns="{PackageRelationships}"><Relationship Id="hdr" Type="{DocumentRelationships}/header"
                Target="{target}" TargetMode="{(external ? "External" : "Internal")}"/></Relationships>
                """);
            Put("word/header 1.xml", $"<w:hdr xmlns:w=\"{Word}\"><w:p><w:r><w:t>Header text</w:t></w:r></w:p></w:hdr>");
            void Put(string part, string text)
            {
                using var output = zip.CreateEntry(part).Open();
                output.Write(Encoding.UTF8.GetBytes(text));
            }
        }
        data.Position = 0;
        return data;
    }
}
