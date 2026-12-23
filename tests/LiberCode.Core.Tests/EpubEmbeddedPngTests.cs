using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using LiberCode.Core.Preview;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class EpubEmbeddedPngTests
{
    private const string Tiny = "iVBORw0KGgoAAAANSUhEUgAAAAIAAAADCAYAAAC56t6BAAAAEUlEQVR4nGP4Lyn5HwQZMBgArpkNIQ0cE0AAAAAASUVORK5CYII=";
    private const string Skia = "iVBORw0KGgoAAAANSUhEUgAAAAIAAAADCAYAAAC56t6BAAAABHNCSVQICAgIfAhkiAAAABZJREFUCJljFOs/+Z+BgYGBiQEK4AwAOmACc5uBVXEAAAAASUVORK5CYII=";
    private const string Manifest = """<item id="cover" href="cover.png" media-type="image/png"/>""";
    private const string Img = """<img src="cover.png"/>""";

    [Fact]
    public void DeclaredTinyAndOversizedValidHeaderPreserveBothChaptersAndOnlyCanonicalPixels()
    {
        var small = Convert.FromBase64String(Skia);
        var big = WithHeader(small, 12000, 12000);
        Assert.Equal(new RasterDimensions(12000, 12000), RasterHeaderDimensions.Read(big));
        Assert.False(RasterHeaderDimensions.FitsPixelBudget(RasterHeaderDimensions.Read(big), 4 * 1024 * 1024));
        var bytes = Book(Img, Manifest + """<item id="large" href="large.png" media-type="image/png"/>""",
            [("cover.png", small, 0), ("large.png", big, 0)], second: """<img src="large.png"/>""");
        var original = bytes.ToArray();
        using var stream = new MemoryStream(bytes, false);
        var result = EpubPreviewReader.Read(stream);
        Assert.Equal(new[] { "retained caption", "second caption" }, result.Chapters.Select(chapter => chapter.Text));
        var image = Assert.Single(result.Chapters[0].Images);
        Assert.Equal((2, 3), (image.Width, image.Height));
        Assert.False(result.Chapters[0].HasOmittedImages);
        Assert.True(image.Bytes.Span.IndexOf("sBIT"u8) < 0);
        Assert.True(DocxEmbeddedPngs.TrySanitize(image.Bytes.Span, 4 * 1024 * 1024, 512 * 1024, default,
            out _, out _, out _));
        Assert.Empty(result.Chapters[1].Images);
        Assert.True(result.Chapters[1].HasOmittedImages);
        Assert.Equal(original, bytes);
    }

    [Theory]
    [InlineData("undeclared")]
    [InlineData("duplicate-declaration")]
    [InlineData("escaped-alias")]
    [InlineData("wrong-mime")]
    [InlineData("missing")]
    [InlineData("external")]
    [InlineData("data")]
    [InlineData("absolute")]
    [InlineData("dot")]
    [InlineData("escape")]
    [InlineData("encoded")]
    [InlineData("query")]
    [InlineData("srcset")]
    [InlineData("foreign-attribute")]
    [InlineData("manifest-base")]
    [InlineData("bad-png-crc")]
    [InlineData("zip-crc")]
    [InlineData("symlink")]
    [InlineData("oversized-bytes")]
    public void RefusesUnsafeOrAmbiguousImagesButKeepsInertText(string mode)
    {
        var body = Img;
        var manifest = Manifest;
        var small = Convert.FromBase64String(Tiny);
        int attrs = 0;
        switch (mode)
        {
            case "undeclared": manifest = ""; break;
            case "duplicate-declaration": manifest += """<item id="alias" href="cover.png" media-type="image/png"/>"""; break;
            case "escaped-alias": manifest += """<item id="alias" href="%63over.png" media-type="image/png"/>"""; break;
            case "wrong-mime": manifest = """<item id="cover" href="cover.png" media-type="text/html"/>"""; break;
            case "missing": body = """<img src="missing.png"/>"""; break;
            case "external": body = """<img src="https://example.test/cover.png"/>"""; break;
            case "data": body = """<img src="data:image/png;base64,AAAA"/>"""; break;
            case "absolute": body = """<img src="/cover.png"/>"""; break;
            case "dot": body = """<img src="./cover.png"/>"""; break;
            case "escape": body = """<img src="../cover.png"/>"""; break;
            case "encoded": body = """<img src="%63over.png"/>"""; break;
            case "query": body = """<img src="cover.png?x"/>"""; break;
            case "srcset": body = """<img src="cover.png" srcset="other.png 2x"/>"""; break;
            case "foreign-attribute": body = """<img src="cover.png" xmlns:x="urn:foreign" x:src="other.png"/>"""; break;
            case "manifest-base": manifest = """<item id="cover" href="cover.png" xml:base="other/" media-type="image/png"/>"""; break;
            case "bad-png-crc": small[29] ^= 1; break;
            case "symlink": attrs = unchecked((int)0xa0000000); break;
            case "oversized-bytes": small = new byte[512 * 1024 + 1]; break;
        }
        var bytes = Book(body, manifest, [("cover.png", small, attrs)]);
        if (mode == "zip-crc") ChangeMemberCrc(bytes, "cover.png");
        var chapter = Assert.Single(Read(bytes).Chapters);
        Assert.Equal("retained caption", chapter.Text);
        Assert.Empty(chapter.Images);
        Assert.True(chapter.HasOmittedImages);
    }

    [Theory]
    [InlineData("""<div hidden="hidden"><img src="cover.png"/></div>""")]
    [InlineData("""<div aria-hidden="true"><img src="cover.png"/></div>""")]
    [InlineData("""<div style="display:none"><img src="cover.png"/></div>""")]
    [InlineData("""<div class="hidden"><img src="cover.png"/></div>""")]
    [InlineData("""<div xml:base="elsewhere/"><img src="cover.png"/></div>""")]
    [InlineData("""<img src="cover.png" onload="ignored"/>""")]
    [InlineData("""<picture><img src="cover.png"/></picture>""")]
    [InlineData("""<template><img src="cover.png"/></template>""")]
    [InlineData("""<svg xmlns="http://www.w3.org/2000/svg"><img src="cover.png"/></svg>""")]
    public void HiddenActiveOrAmbiguousContainersNeverOpenImage(string body)
    {
        var chapter = Assert.Single(Read(Book(body, Manifest, [("cover.png", Convert.FromBase64String(Tiny), 0)])).Chapters);
        Assert.Equal("retained caption", chapter.Text);
        Assert.Empty(chapter.Images);
    }

    [Theory]
    [InlineData("""<base href="https://example.test/"/>""")]
    [InlineData("""<style>img { display: none; }</style>""")]
    [InlineData("""<link rel="stylesheet" href="styles.css"/>""")]
    public void DocumentBaseAndStylesheetDoNotEnableImageProjection(string head)
    {
        var chapter = Assert.Single(Read(Book(Img, Manifest,
            [("cover.png", Convert.FromBase64String(Tiny), 0)], head: head)).Chapters);
        Assert.Equal("retained caption", chapter.Text);
        Assert.Empty(chapter.Images);
        Assert.True(chapter.HasOmittedImages);
    }

    [Theory]
    [InlineData("%62ook.opf")]
    [InlineData("./book.opf")]
    public void ContainerAliasKeepsExistingTextButNeverAdmitsImages(string rootfile)
    {
        var chapter = Assert.Single(Read(Book(Img, Manifest,
            [("cover.png", Convert.FromBase64String(Tiny), 0)], rootfile: rootfile)).Chapters);
        Assert.Equal("retained caption", chapter.Text);
        Assert.Empty(chapter.Images);
    }

    [Theory]
    [InlineData("manifest")]
    [InlineData("spine")]
    [InlineData("rootfiles")]
    [InlineData("rootfile")]
    public void AmbiguousDuplicatePackageStructureKeepsExistingTextButNeverAdmitsImages(string duplicate)
    {
        var chapter = Assert.Single(Read(Book(Img, Manifest,
            [("cover.png", Convert.FromBase64String(Tiny), 0)], duplicate: duplicate)).Chapters);
        Assert.Equal("retained caption", chapter.Text);
        Assert.Empty(chapter.Images);
    }

    [Fact]
    public void FourAttemptsIncludeInvalidCandidatesAndAreSharedAcrossChapters()
    {
        var tiny = Convert.FromBase64String(Tiny);
        var result = Read(Book("""<img src="missing.png"/>""" + Img + Img, Manifest, [("cover.png", tiny, 0)],
            second: Img + Img));
        Assert.Equal(2, result.Chapters[0].Images.Count);
        Assert.Single(result.Chapters[1].Images);
        Assert.All(result.Chapters, chapter => Assert.True(chapter.HasOmittedImages));
    }

    [Fact]
    public void InvalidMembersChargeInputBudgetAndLaterTinyDoesNotDecode()
    {
        var malformed = new byte[512 * 1024];
        var tiny = Convert.FromBase64String(Tiny);
        var result = Read(Book("""<img src="bad.png"/><img src="also.png"/>""" + Img,
            Manifest + """<item id="bad" href="bad.png" media-type="image/png"/><item id="also" href="also.png" media-type="image/png"/>""",
            [("bad.png", malformed, 0), ("also.png", malformed, 0), ("cover.png", tiny, 0)]));
        var chapter = Assert.Single(result.Chapters);
        Assert.Empty(chapter.Images);
        Assert.True(chapter.HasOmittedImages);
        Assert.Equal("retained caption", chapter.Text);
    }

    [Fact]
    public void PixelBudgetIsSharedAcrossChapters()
    {
        var big = MakePng(2048, 2048);
        var result = Read(Book("""<img src="large.png"/>""", Manifest + """<item id="large" href="large.png" media-type="image/png"/>""",
            [("large.png", big, 0), ("cover.png", Convert.FromBase64String(Tiny), 0)], second: Img));
        Assert.Single(result.Chapters[0].Images);
        Assert.Empty(result.Chapters[1].Images);
        Assert.True(result.Chapters[1].HasOmittedImages);
    }

    private static EpubBookPreview Read(byte[] bytes)
    {
        using var stream = new MemoryStream(bytes, false);
        return EpubPreviewReader.Read(stream);
    }

    private static byte[] Book(string body, string manifest, (string Name, byte[] Data, int Attributes)[] items, string? second = null, string? head = null, string rootfile = "book.opf", string? duplicate = null)
    {
        using var buffer = new MemoryStream();
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            var rootfileExtra = duplicate == "rootfile" ? """<rootfile full-path="conflict.opf"/>""" : "";
            var rootfilesExtra = duplicate == "rootfiles" ? """<rootfiles><rootfile full-path="conflict.opf"/></rootfiles>""" : "";
            Put("META-INF/container.xml", "<container><rootfiles><rootfile full-path=\"" + rootfile + "\"/>" +
                rootfileExtra + "</rootfiles>" + rootfilesExtra + "</container>");
            var secondManifest = second is null ? "" : """<item id="two" href="two.xhtml" media-type="application/xhtml+xml"/>""";
            var secondSpine = second is null ? "" : """<itemref idref="two"/>""";
            var extraManifest = duplicate == "manifest" ? """<manifest><item id="conflict" href="cover.png" media-type="text/html"/></manifest>""" : "";
            var extraSpine = duplicate == "spine" ? """<spine><itemref idref="conflict"/></spine>""" : "";
            Put("book.opf", "<package><manifest>" + manifest + """<item id="one" href="one.xhtml" media-type="application/xhtml+xml"/>""" +
                secondManifest + "</manifest>" + extraManifest + "<spine><itemref idref=\"one\"/>" + secondSpine +
                "</spine>" + extraSpine + "</package>");
            Put("one.xhtml", "<html>" + (head is null ? "" : "<head>" + head + "</head>") +
                "<body><p>retained caption</p>" + body + "</body></html>");
            if (second is not null) Put("two.xhtml", "<html><body><p>second caption</p>" + second + "</body></html>");
            foreach (var (name, data, attributes) in items)
            {
                var entry = zip.CreateEntry(name, CompressionLevel.NoCompression);
                if (attributes != 0) entry.ExternalAttributes = attributes;
                using var item = entry.Open();
                item.Write(data);
            }
            void Put(string name, string text)
            {
                using var entry = zip.CreateEntry(name, CompressionLevel.NoCompression).Open();
                entry.Write(Encoding.UTF8.GetBytes(text));
            }
        }
        return buffer.ToArray();
    }

    private static void ChangeMemberCrc(byte[] bytes, string name)
    {
        var target = Encoding.UTF8.GetBytes(name);
        for (var i = 0; i < bytes.Length - 46 - target.Length; i++)
        {
            var span = bytes.AsSpan(i);
            if (BinaryPrimitives.ReadUInt32LittleEndian(span) != 0x02014b50 ||
                BinaryPrimitives.ReadUInt16LittleEndian(span[28..]) != target.Length ||
                !span.Slice(46, target.Length).SequenceEqual(target)) continue;
            var local = (int)BinaryPrimitives.ReadUInt32LittleEndian(span[42..]);
            var crc = BinaryPrimitives.ReadUInt32LittleEndian(span[16..]) ^ 1u;
            BinaryPrimitives.WriteUInt32LittleEndian(span[16..], crc);
            BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(local + 14), crc);
            return;
        }
        throw new InvalidOperationException("Synthetic ZIP member central entry not found.");
    }

    private static byte[] WithHeader(byte[] png, uint width, uint height)
    {
        var result = png.ToArray();
        BinaryPrimitives.WriteUInt32BigEndian(result.AsSpan(16), width);
        BinaryPrimitives.WriteUInt32BigEndian(result.AsSpan(20), height);
        BinaryPrimitives.WriteUInt32BigEndian(result.AsSpan(29), Crc(result.AsSpan(12, 17)));
        return result;
    }

    private static byte[] MakePng(int width, int height)
    {
        using var png = new MemoryStream();
        png.Write(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 });
        Span<byte> header = stackalloc byte[13]; header.Clear();
        BinaryPrimitives.WriteUInt32BigEndian(header, (uint)width);
        BinaryPrimitives.WriteUInt32BigEndian(header[4..], (uint)height);
        header[8] = 8;
        WriteChunk(png, "IHDR"u8, header);
        using var compressed = new MemoryStream();
        using (var zlib = new ZLibStream(compressed, CompressionLevel.Fastest, leaveOpen: true))
        {
            var row = new byte[width + 1];
            for (var y = 0; y < height; y++) zlib.Write(row);
        }
        WriteChunk(png, "IDAT"u8, compressed.ToArray());
        WriteChunk(png, "IEND"u8, []);
        return png.ToArray();
    }

    private static void WriteChunk(Stream output, ReadOnlySpan<byte> name, ReadOnlySpan<byte> data)
    {
        Span<byte> size = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(size, (uint)data.Length);
        output.Write(size);
        var payload = new byte[4 + data.Length];
        name.CopyTo(payload); data.CopyTo(payload.AsSpan(4));
        output.Write(payload);
        BinaryPrimitives.WriteUInt32BigEndian(size, Crc(payload));
        output.Write(size);
    }

    private static uint Crc(ReadOnlySpan<byte> bytes)
    {
        var crc = uint.MaxValue;
        foreach (var value in bytes)
        {
            crc ^= value;
            for (var bit = 0; bit < 8; bit++) crc = (crc >> 1) ^ ((crc & 1) != 0 ? 0xedb88320u : 0u);
        }
        return ~crc;
    }
}
