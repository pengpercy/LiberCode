using LiberCode.Core.Orchestration;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class LocalMarkdownImageTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("libercode-md-image-");

    // Valid 1x1 PNG header + bytes (>= 12 bytes)
    private static readonly byte[] MinimalPng =
    [
        0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A,
        0x00, 0x00, 0x00, 0x0D, 0x49, 0x48, 0x44, 0x52
    ];

    [Fact]
    public void ParsesStandaloneAndInlineMarkdownImages()
    {
        Assert.True(TranscriptMarkdown.TryReadStandaloneImage(
            "![Ubuntu screenshot](/Users/percy/Pictures/LiberCode-v0.1.23-Ubuntu.png)",
            out var alt, out var target));
        Assert.Equal("Ubuntu screenshot", alt);
        Assert.Equal("/Users/percy/Pictures/LiberCode-v0.1.23-Ubuntu.png", target);

        Assert.True(TranscriptMarkdown.TryReadStandaloneImage(
            "![With parens](/tmp/screen (1).png)",
            out var parenAlt, out var parenTarget));
        Assert.Equal("With parens", parenAlt);
        Assert.Equal("/tmp/screen (1).png", parenTarget);

        Assert.False(TranscriptMarkdown.TryReadStandaloneImage(
            "Before ![inline](/tmp/a.png) after",
            out _, out _));

        Assert.True(TranscriptMarkdown.TryReadInlineImage(
            "Before ![inline](/tmp/a.png) after", 7, out var inlineAlt, out var inlineTarget, out var end));
        Assert.Equal("inline", inlineAlt);
        Assert.Equal("/tmp/a.png", inlineTarget);
        Assert.Equal(" after", "Before ![inline](/tmp/a.png) after"[end..]);
    }

    [Fact]
    public void ThreadFindSkipsStandaloneImageCardAndKeepsInlineAltText()
    {
        var md = "Intro line\n\n![Captured shot](/tmp/shot.png)\n\nOutro with ![badge](/tmp/b.png) text";
        var blocks = ThreadFind.VisibleMarkdownBlocks(md).ToArray();
        Assert.Equal(["Intro line", "Outro with badge text"], blocks);
    }

    [Fact]
    public void OpensValidLocalRasterAndRejectsNonRasterOrRemote()
    {
        var pngPath = Path.Combine(_root.FullName, "sample shot.png");
        File.WriteAllBytes(pngPath, MinimalPng);

        Assert.True(LocalMarkdownImage.TryOpenRaster(pngPath, null, out var stream1, out var resolved1));
        using (stream1)
            Assert.Equal(Path.GetFullPath(pngPath), resolved1);

        var fileUri = new Uri(pngPath).AbsoluteUri;
        Assert.True(LocalMarkdownImage.TryOpenRaster(fileUri, null, out var stream2, out _));
        stream2.Dispose();

        Assert.True(LocalMarkdownImage.TryOpenRaster("sample shot.png", _root.FullName, out var stream3, out _));
        stream3.Dispose();

        var svgPath = Path.Combine(_root.FullName, "vector.svg");
        File.WriteAllText(svgPath, "<svg xmlns=\"http://www.w3.org/2000/svg\"></svg>");
        Assert.False(LocalMarkdownImage.TryOpenRaster(svgPath, null, out _, out _));

        Assert.False(LocalMarkdownImage.TryOpenRaster("https://example.com/image.png", null, out _, out _));
        Assert.False(LocalMarkdownImage.TryOpenRaster("//server/share/image.png", null, out _, out _));
        Assert.False(LocalMarkdownImage.TryOpenRaster(Path.Combine(_root.FullName, "missing.png"), null, out _, out _));
    }

    public void Dispose() => _root.Delete(recursive: true);
}
