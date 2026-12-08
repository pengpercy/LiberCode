using System.Buffers.Binary;
using LiberCode.Core.Preview;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3RasterHeaderDimensionsTests
{
    private static readonly byte[] PngSignature = [137, 80, 78, 71, 13, 10, 26, 10];
    private const string RotatedPng =
        "iVBORw0KGgoAAAANSUhEUgAAAAIAAAADCAAAAACcgYFdAAAAGmVYSWZJSSoACAAAAAEAEgEDAAEAAAAGAAAAAAAAALdIESkAAAALSURBVHicY2CAAgAACQAB+1K4qQAAAABJRU5ErkJggg==";

    // Frozen T3 imageDimensions.test.ts:20.
    [Fact]
    public void ReadsPngIhdr()
    {
        var png = Join(PngSignature, Big32(13), "IHDR"u8.ToArray(), Big32(1600), Big32(900));
        Assert.Equal(new RasterDimensions(1600, 900), RasterHeaderDimensions.Read(png));
        Assert.Equal(LocalMediaPreviewError.UnsupportedType, LocalMediaPreviewPolicy.Inspect(png).Error);
    }

    // Frozen T3 imageDimensions.test.ts:33, including the exact truncated prefix.
    [Fact]
    public void SwapsPngExifAxesOnlyWithCompleteExifChunk()
    {
        var png = Convert.FromBase64String(RotatedPng);
        Assert.Equal(new RasterDimensions(3, 2), RasterHeaderDimensions.Read(png));
        Assert.Equal(new RasterDimensions(2, 3), RasterHeaderDimensions.Read(png.AsSpan(0, 70)));
    }

    // Frozen T3 imageDimensions.test.ts:42.
    [Fact]
    public void ReadsGifLogicalScreen()
    {
        Assert.Equal(new RasterDimensions(320, 240),
            RasterHeaderDimensions.Read(Join("GIF89a"u8.ToArray(), Little16(320), Little16(240))));
    }

    // Frozen T3 imageDimensions.test.ts:49.
    [Fact]
    public void ReadsJpegFrameAfterAppSegment()
    {
        Assert.Equal(new RasterDimensions(720, 1400),
            RasterHeaderDimensions.Read(Join([255, 216], App1("Exif\0\0"u8.ToArray()), Sof(720, 1400))));
    }

    // Frozen T3 imageDimensions.test.ts:58, all four branches.
    [Fact]
    public void SwapsJpegExifAxesBeforeOrAfterFrameButNotForUprightOrXmp()
    {
        byte[] tiff = [77, 77, 0, 42, 0, 0, 0, 8, 0, 1, 1, 18, 0, 3, 0, 0, 0, 1, 0, 6, 0, 0, 0, 0, 0, 0];
        var exif = App1(Join("Exif\0\0"u8.ToArray(), tiff));
        var sof = Sof(4032, 3024);
        var expected = new RasterDimensions(3024, 4032);
        Assert.Equal(expected, RasterHeaderDimensions.Read(Join([255, 216], exif, sof)));

        var fullSof = Join([255, 192], Big16(11), [8], Big16(3024), Big16(4032), [1, 1, 0x11, 0]);
        Assert.Equal(expected, RasterHeaderDimensions.Read(Join([255, 216], fullSof, exif, [255, 218])));

        var xmp = App1("http://ns.adobe.com/xap/1.0/\0"u8.ToArray());
        Assert.Equal(expected, RasterHeaderDimensions.Read(Join([255, 216], exif, xmp, sof)));
        tiff[19] = 1;
        Assert.Equal(new RasterDimensions(4032, 3024),
            RasterHeaderDimensions.Read(Join([255, 216], App1(Join("Exif\0\0"u8.ToArray(), tiff)), sof)));
    }

    // Frozen T3 imageDimensions.test.ts:90, all three variants.
    [Fact]
    public void ReadsAllThreeWebPDimensionLayouts()
    {
        const uint packed = (800 - 1) | ((600 - 1) << 14);
        var expected = new RasterDimensions(800, 600);
        Assert.Equal(expected, RasterHeaderDimensions.Read(Riff("VP8 "u8.ToArray(),
            Join([0, 0, 0, 0x9d, 0x01, 0x2a], Little16(800), Little16(600)))));
        Assert.Equal(expected, RasterHeaderDimensions.Read(Riff("VP8L"u8.ToArray(), [0x2f, ..Little32(packed)])));
        Assert.Equal(expected, RasterHeaderDimensions.Read(Riff("VP8X"u8.ToArray(), [0, 0, 0, 0, 31, 3, 0, 87, 2, 0])));
    }

    [Fact]
    public void BoundedProbeHandlesMissingBytesAndHugeUnsignedDimensions()
    {
        var oversized = Join(PngSignature, Big32(13), "IHDR"u8.ToArray(), Big32(uint.MaxValue), Big32(uint.MaxValue));
        Assert.Equal(new RasterDimensions(uint.MaxValue, uint.MaxValue), RasterHeaderDimensions.Read(oversized));
        Assert.False(RasterHeaderDimensions.FitsPixelBudget(RasterHeaderDimensions.Read(oversized), 16_000_000));
        var image = Convert.FromBase64String(RotatedPng);
        for (var i = 0; i < image.Length; i++) _ = RasterHeaderDimensions.Read(image.AsSpan(0, i));
        Assert.Null(RasterHeaderDimensions.Read(oversized.AsSpan(0, 23)));
        Assert.Null(RasterHeaderDimensions.Read([255, 216, 255, 225, 255, 255]));
        var segment = App1(new byte[ushort.MaxValue - 2]);
        Assert.Null(RasterHeaderDimensions.Read(Join([255, 216], segment, segment, segment, segment, segment, Sof(1, 1))));
    }

    private static byte[] Sof(ushort width, ushort height) =>
        Join([255, 192], Big16(17), [8], Big16(height), Big16(width));
    private static byte[] App1(byte[] body) => Join([255, 225], Big16(checked((ushort)(body.Length + 2))), body);
    private static byte[] Riff(byte[] chunk, byte[] body) =>
        Join("RIFF"u8.ToArray(), Big32(0), "WEBP"u8.ToArray(), chunk, Big32((uint)body.Length), body);
    private static byte[] Join(params byte[][] parts) => parts.SelectMany(part => part).ToArray();
    private static byte[] Big16(ushort value) { var bytes = new byte[2]; BinaryPrimitives.WriteUInt16BigEndian(bytes, value); return bytes; }
    private static byte[] Little16(ushort value) { var bytes = new byte[2]; BinaryPrimitives.WriteUInt16LittleEndian(bytes, value); return bytes; }
    private static byte[] Big32(uint value) { var bytes = new byte[4]; BinaryPrimitives.WriteUInt32BigEndian(bytes, value); return bytes; }
    private static byte[] Little32(uint value) { var bytes = new byte[4]; BinaryPrimitives.WriteUInt32LittleEndian(bytes, value); return bytes; }
}
