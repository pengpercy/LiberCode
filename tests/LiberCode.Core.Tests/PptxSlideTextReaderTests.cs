using System.IO.Compression;
using System.Text;
using LiberCode.Core.Preview;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class PptxSlideTextReaderTests
{
    private const string P = "http://schemas.openxmlformats.org/presentationml/2006/main";
    private const string A = "http://schemas.openxmlformats.org/drawingml/2006/main";
    private const string R = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    private const string Relationships = "http://schemas.openxmlformats.org/package/2006/relationships";
    private const string MainType = "application/vnd.openxmlformats-officedocument.presentationml.presentation.main+xml";
    private const string SlideType = "application/vnd.openxmlformats-officedocument.presentationml.slide+xml";

    [Fact]
    public void ReadsDeclaredSlideOrderAndOrdinaryDirectShapeTextWithoutMutatingPackage()
    {
        var snapshot = Package();
        var original = snapshot.ToArray();
        var result = PptxSlideTextReader.Read(snapshot);
        Assert.Equal(2, result.Slides.Count);
        Assert.Equal(new[] { "Second stored slide", "Hello world\nnext" }, result.Slides[0].Paragraphs);
        Assert.Equal(new[] { "First stored slide" }, result.Slides[1].Paragraphs);
        Assert.Equal(original, snapshot);
    }

    [Theory]
    [InlineData("slides/../slides/slide2.xml", "Internal")]
    [InlineData("slides/%73lide2.xml", "Internal")]
    [InlineData("slides/slide02.xml", "Internal")]
    [InlineData("slides/slide2.xml", "External")]
    [InlineData("slides/slide1.xml", "Internal")]
    [InlineData("slides/slide2.xml", "Unknown")]
    public void RejectsAliasAmbiguousOrNonInternalSlideTargets(string target, string mode) =>
        Assert.Throws<InvalidDataException>(() => PptxSlideTextReader.Read(Package(secondTarget: target, secondMode: mode)));

    [Fact]
    public void AcceptsExactAbsoluteInternalPackageMemberWithoutFilesystemInterpretation()
    {
        var result = PptxSlideTextReader.Read(Package(secondTarget: "/ppt/slides/slide2.xml"));
        Assert.Equal("Second stored slide", result.Slides[0].Paragraphs[0]);
    }

    [Theory]
    [InlineData("duplicate-id")]
    [InlineData("duplicate-rel")]
    [InlineData("duplicate-root-id")]
    [InlineData("duplicate-office-document")]
    [InlineData("missing-second")]
    [InlineData("wrong-main-type")]
    [InlineData("wrong-slide-type")]
    [InlineData("duplicate-type")]
    [InlineData("case-alias-type")]
    [InlineData("case-alias-member")]
    [InlineData("attribute-budget")]
    [InlineData("hidden-slide")]
    [InlineData("hidden-shape")]
    [InlineData("xml-base")]
    [InlineData("alternate-content")]
    [InlineData("dtd")]
    [InlineData("missing-shape-tree")]
    [InlineData("oversize-later")]
    public void InvalidLaterPartOrMetadataRejectsWholeProjection(string variant) =>
        Assert.Throws<InvalidDataException>(() => PptxSlideTextReader.Read(Package(variant: variant)));

    [Fact]
    public void CrcDamageInSelectedPartRefusesRatherThanUsingChangedText()
    {
        var snapshot = Package();
        var marker = "First stored slide"u8;
        var index = snapshot.AsSpan().IndexOf(marker);
        Assert.True(index >= 0);
        snapshot[index] = (byte)'X';
        Assert.Throws<InvalidDataException>(() => PptxSlideTextReader.Read(snapshot));
    }

    [Fact]
    public void CancellationAndOversizedInputDoNotReturnAProjection()
    {
        var bytes = Package();
        using var cancel = new CancellationTokenSource();
        cancel.Cancel();
        Assert.Throws<OperationCanceledException>(() => PptxSlideTextReader.Read(bytes, cancel.Token));
        Assert.Throws<InvalidDataException>(() => PptxSlideTextReader.Read(new byte[PptxSlideTextReader.MaximumArchiveBytes + 1]));
    }

    private static byte[] Package(string secondTarget = "slides/slide2.xml", string secondMode = "Internal",
        string variant = "")
    {
        using var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            var mainType = variant == "wrong-main-type" ? "application/vnd.ms-powerpoint.presentation.macroEnabled.main+xml" : MainType;
            var laterType = variant == "wrong-slide-type" ? "application/xml" : SlideType;
            var extraType = variant == "duplicate-type" ? $"""<Override PartName="/ppt/slides/slide1.xml" ContentType="{SlideType}"/>""" :
                variant == "case-alias-type" ? $"""<Override PartName="/ppt/slides/SLIDE1.XML" ContentType="{SlideType}"/>""" : "";
            Put("[Content_Types].xml", $"""
                <Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types">
                  <Override PartName="/ppt/presentation.xml" ContentType="{mainType}"/>
                  <Override PartName="/ppt/slides/slide1.xml" ContentType="{laterType}"/>
                  <Override PartName="/ppt/slides/slide2.xml" ContentType="{SlideType}"/>
                  {extraType}
                </Types>
                """);
            var rootExtra = variant == "duplicate-root-id"
                ? $"""<Relationship Id="root" Type="{R}/metadata" Target="meta.xml"/>"""
                : variant == "duplicate-office-document"
                    ? $"""<Relationship Id="another" Type="{R}/officeDocument" Target="ppt/presentation.xml"/>""" : "";
            Put("_rels/.rels", $"""
                <Relationships xmlns="{Relationships}">
                  <Relationship Id="root" Type="{R}/officeDocument" Target="ppt/presentation.xml"/>{rootExtra}
                </Relationships>
                """);
            var laterId = variant == "duplicate-id" ? "256" : "257";
            Put("ppt/presentation.xml", $"""
                <p:presentation xmlns:p="{P}" xmlns:r="{R}">
                  <p:sldIdLst><p:sldId id="256" r:id="two"/><p:sldId id="{laterId}" r:id="one"/></p:sldIdLst>
                </p:presentation>
                """);
            var extraRel = variant == "duplicate-rel" ? $"""<Relationship Id="two" Type="{R}/slide" Target="slides/slide3.xml"/>""" : "";
            Put("ppt/_rels/presentation.xml.rels", $"""
                <Relationships xmlns="{Relationships}">
                  <Relationship Id="one" Type="{R}/slide" Target="slides/slide1.xml"/>
                  <Relationship Id="two" Type="{R}/slide" Target="{secondTarget}" TargetMode="{secondMode}"/>
                  {extraRel}
                </Relationships>
                """);
            var later = Slide("First stored slide", variant: variant);
            if (variant != "missing-second") Put("ppt/slides/slide1.xml", later);
            if (variant == "case-alias-member") Put("ppt/slides/SLIDE1.XML", later);
            // Hidden/opaque group contents are not ordinary direct shapes and are never projected.
            Put("ppt/slides/slide2.xml", Slide("Second stored slide", addBody: true));
            Put("ppt/notesSlides/notesSlide1.xml", "<notes>UNSELECTED NOTE NOT PROJECTED</notes>");
            void Put(string name, string text)
            {
                using var writer = new StreamWriter(zip.CreateEntry(name, CompressionLevel.NoCompression).Open(), new UTF8Encoding(false));
                writer.Write(text);
            }
        }
        return stream.ToArray();
    }

    private static string Slide(string title, bool addBody = false, string variant = "")
    {
        if (variant == "missing-shape-tree") return $"""<p:sld xmlns:p="{P}"><p:cSld/></p:sld>""";
        var attr = variant == "hidden-slide" ? " show=\"0\"" :
            variant == "xml-base" ? " xml:base=\"literal\"" : "";
        var hidden = variant == "hidden-shape" ? " hidden=\"1\"" : "";
        var extras = variant == "alternate-content"
            ? """<mc:AlternateContent xmlns:mc="http://schemas.openxmlformats.org/markup-compatibility/2006"/>"""
            : variant == "oversize-later" ? new string(' ', PptxSlideTextReader.MaximumPartBytes) :
            variant == "attribute-budget" ? "<a:ignored " + string.Join(" ", Enumerable.Range(0, 48_001).Select(i => $"a{i}=\"x\"")) + "/>" : "";
        var dtd = variant == "dtd" ? "<!DOCTYPE sld [<!ENTITY harmless 'fixture'>]>" : "";
        var body = addBody ? "<a:p><a:r><a:t>Hello </a:t></a:r><a:r><a:t>world</a:t></a:r><a:br/><a:r><a:t>next</a:t></a:r><a:fld><a:t>FIELD OMITTED</a:t></a:fld></a:p>" : "";
        return $"""
            {dtd}<p:sld xmlns:p="{P}" xmlns:a="{A}"{attr}>
              <p:cSld><p:spTree>
                <p:sp><p:nvSpPr><p:cNvPr id="2" name="Title"{hidden}/></p:nvSpPr>
                  <p:txBody><a:p><a:r><a:t>{title}</a:t></a:r></a:p>{body}</p:txBody>
                </p:sp>
                <p:grpSp><p:sp><p:txBody><a:p><a:r><a:t>GROUP OMITTED</a:t></a:r></a:p></p:txBody></p:sp></p:grpSp>
                {extras}
              </p:spTree></p:cSld>
            </p:sld>
            """;
    }
}
