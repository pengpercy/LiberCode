using System.IO.Compression;
using System.Text;
using LiberCode.Core.Preview;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class DocxDecimalNumberingTests
{
    private const string Word = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
    private const string Rel = "http://schemas.openxmlformats.org/officeDocument/2006/relationships/";
    private const string Package = "http://schemas.openxmlformats.org/package/2006/relationships";

    [Fact]
    public void ExistingNumberingAndStylesPreserveIndependentListsAndExactSourceBytes()
    {
        using var source = Fixture();
        var before = source.ToArray();
        var preview = DocxDocumentPreview.Read(source);
        Assert.Equal(new[] { "5. Alpha", "5. Beta", "6. Gamma", "Unnumbered", "7. Delta" },
            preview.Lines.Select(row => row.Text));
        Assert.True(preview.Lines[1].Bold);
        Assert.Equal(22, preview.Lines[1].FontHalfPoints);
        Assert.Contains("word/numbering.xml", preview.RetainedParts);
        Assert.Contains("word/styles.xml", preview.RetainedParts);
        Assert.Equal(before, source.ToArray());
    }

    [Theory]
    [InlineData("missing relationship")]
    [InlineData("non-canonical target")]
    [InlineData("external target")]
    [InlineData("unsupported format")]
    [InlineData("duplicate instance")]
    [InlineData("duplicate definition")]
    [InlineData("override")]
    [InlineData("missing start")]
    public void UnsupportedNumberingNeverInventsAListLabel(string mode)
    {
        using var source = Fixture(mode);
        var preview = DocxDocumentPreview.Read(source);
        var row = Assert.Single(preview.Lines, line => line.Text == "Alpha");
        Assert.False(row.Bold);
        if (mode is "missing relationship" or "non-canonical target" or "external target")
            Assert.DoesNotContain("word/numbering.xml", preview.RetainedParts);
        Assert.DoesNotContain(preview.Lines, line => line.Text == "5. Alpha");
    }

    private static MemoryStream Fixture(string mode = "")
    {
        var parts = new Dictionary<string, string>();
        string P(string words, int id, string style = "") =>
            $"""<w:p><w:pPr>{style}<w:numPr><w:ilvl w:val="0"/><w:numId w:val="{id}"/></w:numPr></w:pPr><w:r><w:t>{words}</w:t></w:r></w:p>""";
        parts["word/document.xml"] = $"""
            <w:document xmlns:w="{Word}"><w:body>{P("Alpha", 1)}{P("Beta", 2, """<w:pStyle w:val="ListEmphasis"/>""")}
            {P("Gamma", 1)}{P("Unnumbered", 99)}{P("Delta", 1)}</w:body></w:document>
            """;
        parts["word/styles.xml"] = $"""
            <w:styles xmlns:w="{Word}"><w:style w:type="paragraph" w:styleId="ListEmphasis">
            <w:rPr><w:b/><w:sz w:val="22"/></w:rPr></w:style></w:styles>
            """;
        var format = mode == "unsupported format" ? "upperRoman" : "decimal";
        var start = mode == "missing start" ? "" : """<w:start w:val="5"/>""";
        var definition = $"""<w:abstractNum w:abstractNumId="0"><w:lvl w:ilvl="0">{start}<w:numFmt w:val="{format}"/><w:lvlText w:val="%1."/></w:lvl></w:abstractNum>""";
        var firstExtra = mode == "override" ? """<w:lvlOverride w:ilvl="0"><w:startOverride w:val="19"/></w:lvlOverride>""" : "";
        var first = $"""<w:num w:numId="1"><w:abstractNumId w:val="0"/>{firstExtra}</w:num>""";
        var second = """<w:num w:numId="2"><w:abstractNumId w:val="0"/></w:num>""";
        parts["word/numbering.xml"] = $"""
            <w:numbering xmlns:w="{Word}">{definition}{(mode == "duplicate definition" ? definition : "")}
            {first}{second}{(mode == "duplicate instance" ? first : "")}</w:numbering>
            """;
        var target = mode == "non-canonical target" ? "./numbering.xml" : "numbering.xml";
        var targetMode = mode == "external target" ? """ TargetMode="External" """ : "";
        var relationship = $"""<Relationship Id="num" Type="{Rel}numbering" Target="{target}"{targetMode}/>""";
        parts["word/_rels/document.xml.rels"] = $"""
            <Relationships xmlns="{Package}">{(mode == "missing relationship" ? "" : relationship)}</Relationships>
            """;
        var result = new MemoryStream();
        using (var archive = new ZipArchive(result, ZipArchiveMode.Create, leaveOpen: true))
            foreach (var (name, xml) in parts)
                using (var part = archive.CreateEntry(name).Open()) part.Write(Encoding.UTF8.GetBytes(xml));
        result.Position = 0;
        return result;
    }
}
