using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using LiberCode.Core.Preview;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class OdtEmbeddedPngTests
{
    private const string Tiny = "iVBORw0KGgoAAAANSUhEUgAAAAIAAAADCAYAAAC56t6BAAAAEUlEQVR4nGP4Lyn5HwQZMBgArpkNIQ0cE0AAAAAASUVORK5CYII=";
    private const string Skia = "iVBORw0KGgoAAAANSUhEUgAAAAIAAAADCAYAAAC56t6BAAAABHNCSVQICAgIfAhkiAAAABZJREFUCJljFOs/+Z+BgYGBiQEK4AwAOmACc5uBVXEAAAAASUVORK5CYII=";
    private const string Mime = "application/vnd.oasis.opendocument.text";
    private const string PathName = "Pictures/cover.png";
    private const string Entry = """<manifest:file-entry manifest:full-path="Pictures/cover.png" manifest:media-type="image/png"/>""";
    private const string Frame = """<draw:frame draw:name="Picture" text:anchor-type="as-char" svg:width="1cm" svg:height="1cm"><draw:image xlink:href="Pictures/cover.png" xlink:type="simple" xlink:show="embed" xlink:actuate="onLoad"/></draw:frame>""";

    [Fact]
    public void StandardDeclaredInlinePngPreservesTextAndRejectsOversizeValidHeader()
    {
        var small = Convert.FromBase64String(Skia);
        var large = Header(small, 12000, 12000);
        Assert.Equal(new RasterDimensions(12000, 12000), RasterHeaderDimensions.Read(large));
        Assert.False(RasterHeaderDimensions.FitsPixelBudget(RasterHeaderDimensions.Read(large), 4 * 1024 * 1024));
        var bytes = Book(Frame, Entry + """<manifest:file-entry manifest:full-path="Pictures/large.png" manifest:media-type="image/png"/>""",
            [(PathName, small, 0), ("Pictures/large.png", large, 0)],
            second: Frame.Replace("cover.png", "large.png", StringComparison.Ordinal));
        var original = bytes.ToArray();
        var result = Read(bytes);
        Assert.Equal(new[] { "retained caption", "second caption" }, Captions(result));
        var image = Assert.Single(result.Images);
        Assert.Equal((2, 3), (image.Width, image.Height));
        Assert.True(image.Bytes.Span.IndexOf("sBIT"u8) < 0);
        Assert.True(DocxEmbeddedPngs.TrySanitize(image.Bytes.Span, 4 * 1024 * 1024, 512 * 1024, default, out _, out _, out _));
        Assert.True(result.HasOmittedImages);
        Assert.Equal(original, bytes);
    }

    [Theory]
    [InlineData("undeclared")]
    [InlineData("duplicate")]
    [InlineData("escaped-alias")]
    [InlineData("wrong-mime")]
    [InlineData("wrong-root-mime")]
    [InlineData("wrong-mimetype")]
    [InlineData("no-manifest")]
    [InlineData("no-mimetype")]
    [InlineData("duplicate-manifest")]
    [InlineData("encrypted")]
    [InlineData("manifest-xml-base")]
    [InlineData("content-xml-base")]
    [InlineData("duplicate-body")]
    [InlineData("duplicate-text")]
    [InlineData("unsafe-manifest-path")]
    [InlineData("external")]
    [InlineData("data")]
    [InlineData("absolute")]
    [InlineData("dot")]
    [InlineData("escape")]
    [InlineData("encoded")]
    [InlineData("query")]
    [InlineData("wrong-case")]
    [InlineData("missing")]
    [InlineData("alternate")]
    [InlineData("binary-data")]
    [InlineData("foreign-attribute")]
    [InlineData("styled-frame")]
    [InlineData("styled-paragraph")]
    [InlineData("hidden-paragraph")]
    [InlineData("wrong-anchor")]
    [InlineData("link-show")]
    [InlineData("active")]
    [InlineData("bad-png-crc")]
    [InlineData("zip-image-crc")]
    [InlineData("zip-content-crc")]
    [InlineData("zip-manifest-crc")]
    [InlineData("symlink")]
    [InlineData("oversized-bytes")]
    public void UnsafeOrAmbiguousImageIsOmittedButExistingCaptionIsIntact(string mode)
    {
        var frame = Frame;
        var manifest = Entry;
        var small = Convert.FromBase64String(Tiny);
        int attrs = 0;
        var rootMime = Mime;
        string? mimetype = Mime;
        string? rootAttributes = null, paragraphAttributes = null, extraBody = null, extraText = null, manifestAttributes = null;
        bool noManifest = false, duplicateManifest = false;
        switch (mode)
        {
            case "undeclared": manifest = ""; break;
            case "duplicate": manifest += Entry; break;
            case "escaped-alias": manifest += Entry.Replace("cover.png", "%63over.png", StringComparison.Ordinal); break;
            case "wrong-mime": manifest = Entry.Replace("image/png", "text/html", StringComparison.Ordinal); break;
            case "wrong-root-mime": rootMime = "application/other"; break;
            case "wrong-mimetype": mimetype = "application/other"; break;
            case "no-manifest": noManifest = true; break;
            case "no-mimetype": mimetype = null; break;
            case "duplicate-manifest": duplicateManifest = true; break;
            case "encrypted": manifest = Entry.Replace("/>", "><manifest:encryption-data/></manifest:file-entry>", StringComparison.Ordinal); break;
            case "manifest-xml-base": manifestAttributes = " xml:base=\"other/\""; break;
            case "content-xml-base": rootAttributes = " xml:base=\"other/\""; break;
            case "duplicate-body": extraBody = "<office:body><office:text/></office:body>"; break;
            case "duplicate-text": extraText = "<office:text/>"; break;
            case "unsafe-manifest-path": manifest += Entry.Replace("Pictures/cover.png", "../evil.png", StringComparison.Ordinal); break;
            case "external": frame = ReplacePath("https://example.test/cover.png"); break;
            case "data": frame = ReplacePath("data:image/png;base64,AAAA"); break;
            case "absolute": frame = ReplacePath("/Pictures/cover.png"); break;
            case "dot": frame = ReplacePath("Pictures/./cover.png"); break;
            case "escape": frame = ReplacePath("Pictures/../cover.png"); break;
            case "encoded": frame = ReplacePath("Pictures/%63over.png"); break;
            case "query": frame = ReplacePath("Pictures/cover.png?x"); break;
            case "wrong-case": frame = ReplacePath("Pictures/Cover.png"); break;
            case "missing": frame = ReplacePath("Pictures/missing.png"); break;
            case "alternate": frame = Frame.Replace("</draw:frame>", """<draw:image xlink:href="Pictures/cover.png"/></draw:frame>""", StringComparison.Ordinal); break;
            case "binary-data": frame = Frame.Replace("/></draw:frame>", "><office:binary-data>AAAA</office:binary-data></draw:image></draw:frame>", StringComparison.Ordinal); break;
            case "foreign-attribute": frame = Frame.Replace("xlink:type", "draw:href=\"elsewhere\" xlink:type", StringComparison.Ordinal); break;
            case "styled-frame": frame = Frame.Replace("draw:name", "draw:style-name=\"hidden\" draw:name", StringComparison.Ordinal); break;
            case "styled-paragraph": paragraphAttributes = " text:style-name=\"hidden\""; break;
            case "hidden-paragraph": paragraphAttributes = " text:display=\"none\""; break;
            case "wrong-anchor": frame = Frame.Replace("as-char", "page", StringComparison.Ordinal); break;
            case "link-show": frame = Frame.Replace("embed", "new", StringComparison.Ordinal); break;
            case "active": rootAttributes = null; extraBody = "<office:scripts><office:script/></office:scripts>"; break;
            case "bad-png-crc": small[29] ^= 1; break;
            case "symlink": attrs = unchecked((int)0xa0000000); break;
            case "oversized-bytes": small = new byte[512 * 1024 + 1]; break;
        }
        var bytes = Book(frame, manifest, [(PathName, small, attrs)], rootMime: rootMime,
            mimetype: mimetype, noManifest: noManifest, duplicateManifest: duplicateManifest,
            rootAttributes: rootAttributes, paragraphAttributes: paragraphAttributes,
            extraBody: extraBody, extraText: extraText, manifestAttributes: manifestAttributes);
        if (mode == "zip-image-crc") ChangeMemberCrc(bytes, PathName);
        if (mode == "zip-content-crc") ChangeMemberCrc(bytes, "content.xml");
        if (mode == "zip-manifest-crc") ChangeMemberCrc(bytes, "META-INF/manifest.xml");
        var result = Read(bytes);
        Assert.Equal(new[] { "retained caption" }, Captions(result));
        Assert.Empty(result.Images);
        Assert.True(result.HasOmittedImages);
        static string ReplacePath(string path) => Frame.Replace(PathName, path, StringComparison.Ordinal);
    }

    [Fact]
    public void FourAttemptsIncludeInvalidAndStayWithinDocumentBudget()
    {
        var tiny = Convert.FromBase64String(Tiny);
        var result = Read(Book(Frame.Replace(PathName, "Pictures/missing.png", StringComparison.Ordinal) + Frame + Frame,
            Entry, [(PathName, tiny, 0)], second: Frame + Frame));
        Assert.Equal(3, result.Images.Count);
        Assert.True(result.HasOmittedImages);
        Assert.Equal(new[] { "retained caption", "second caption" }, Captions(result));
    }

    [Fact]
    public void MalformedMembersConsumeAggregateInputBudget()
    {
        var malformed = new byte[512 * 1024];
        var result = Read(Book(Frame.Replace(PathName, "Pictures/bad.png", StringComparison.Ordinal) +
            Frame.Replace(PathName, "Pictures/also.png", StringComparison.Ordinal) + Frame,
            Entry + """<manifest:file-entry manifest:full-path="Pictures/bad.png" manifest:media-type="image/png"/><manifest:file-entry manifest:full-path="Pictures/also.png" manifest:media-type="image/png"/>""",
            [("Pictures/bad.png", malformed, 0), ("Pictures/also.png", malformed, 0), (PathName, Convert.FromBase64String(Tiny), 0)]));
        Assert.Empty(result.Images);
        Assert.True(result.HasOmittedImages);
        Assert.Equal(new[] { "retained caption" }, Captions(result));
    }

    [Fact]
    public void PixelBudgetIsSharedAcrossParagraphs()
    {
        var big = MakePng(2048, 2048);
        var result = Read(Book(Frame.Replace(PathName, "Pictures/large.png", StringComparison.Ordinal),
            Entry + """<manifest:file-entry manifest:full-path="Pictures/large.png" manifest:media-type="image/png"/>""",
            [("Pictures/large.png", big, 0), (PathName, Convert.FromBase64String(Tiny), 0)], second: Frame));
        Assert.Single(result.Images);
        Assert.True(result.HasOmittedImages);
        Assert.Equal(new[] { "retained caption", "second caption" }, Captions(result));
    }

    private static OdtDocumentPreview Read(byte[] bytes)
    {
        using var stream = new MemoryStream(bytes, false);
        return OdtPreviewReader.Read(stream);
    }
    private static string[] Captions(OdtDocumentPreview preview) => preview.Blocks
        .Select(block => string.Concat(block.Runs.Select(run => run.Text))).ToArray();

    private static byte[] Book(string frame, string manifest, (string Name, byte[] Data, int Attributes)[] items,
        string? second = null, string rootMime = Mime, string? mimetype = Mime, bool noManifest = false,
        bool duplicateManifest = false, string? rootAttributes = null, string? paragraphAttributes = null,
        string? extraBody = null, string? extraText = null, string? manifestAttributes = null)
    {
        using var buffer = new MemoryStream();
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            if (mimetype is not null) Put("mimetype", mimetype);
            var manifestXml = "<manifest:manifest xmlns:manifest=\"urn:oasis:names:tc:opendocument:xmlns:manifest:1.0\"" +
                manifestAttributes + "><manifest:file-entry manifest:full-path=\"/\" manifest:media-type=\"" + rootMime +
                "\"/><manifest:file-entry manifest:full-path=\"content.xml\" manifest:media-type=\"text/xml\"/>" + manifest + "</manifest:manifest>";
            if (!noManifest) Put("META-INF/manifest.xml", manifestXml);
            if (duplicateManifest) Put("META-INF/manifest.xml", manifestXml);
            const string root = """
                <office:document-content xmlns:office="urn:oasis:names:tc:opendocument:xmlns:office:1.0"
                  xmlns:text="urn:oasis:names:tc:opendocument:xmlns:text:1.0"
                  xmlns:draw="urn:oasis:names:tc:opendocument:xmlns:drawing:1.0"
                  xmlns:xlink="http://www.w3.org/1999/xlink"
                  xmlns:svg="urn:oasis:names:tc:opendocument:xmlns:svg-compatible:1.0"
                """;
            Put("content.xml", root + rootAttributes + "><office:body><office:text><text:p" + paragraphAttributes +
                ">retained caption" + frame + "</text:p>" + (second is null ? "" : "<text:p>second caption" + second + "</text:p>") +
                "</office:text>" + extraText + "</office:body>" + extraBody + "</office:document-content>");
            foreach (var (name, data, attrs) in items)
            {
                var entry = zip.CreateEntry(name, CompressionLevel.NoCompression);
                if (attrs != 0) entry.ExternalAttributes = attrs;
                using var output = entry.Open();
                output.Write(data);
            }
            void Put(string name, string text)
            {
                using var output = zip.CreateEntry(name, CompressionLevel.NoCompression).Open();
                output.Write(Encoding.UTF8.GetBytes(text));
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

    private static byte[] Header(byte[] png, uint width, uint height)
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
            for (var bit = 0; bit < 8; bit++)
                crc = (crc >> 1) ^ ((crc & 1) != 0 ? 0xedb88320u : 0u);
        }
        return ~crc;
    }
}
