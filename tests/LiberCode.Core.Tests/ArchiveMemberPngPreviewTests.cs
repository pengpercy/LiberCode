using System.Buffers.Binary;
using System.IO.Compression;
using LiberCode.Core.Preview;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class ArchiveMemberPngPreviewTests
{
    // Existing native Skia encoder fixture: ordinary exact 2×3 PNG with valid sBIT.
    private const string NativePng = "iVBORw0KGgoAAAANSUhEUgAAAAIAAAADCAYAAAC56t6BAAAABHNCSVQICAgIfAhkiAAAABZJREFUCJljFOs/+Z+BgYGBiQEK4AwAOmACc5uBVXEAAAAASUVORK5CYII=";

    [Fact]
    public void OriginalOrdinaryZipMemberCanonicalizesFromItsCrcCheckedBytes()
    {
        var raw = Convert.FromBase64String(NativePng);
        var archiveBytes = Zip("folder/plot.PNG", raw);
        var original = archiveBytes.ToArray();
        var archive = LocalArchivePreview.Open("fixture.zip", archiveBytes);
        var entry = Assert.Single(archive.Entries);
        Assert.Equal(LocalArchiveEntryResult.Available, archive.ReadEntry(entry.Path, out var owned));
        Assert.True(ArchiveMemberPngPreview.TryPrepare(entry, owned.Span, default, out var png));
        Assert.Equal(new RasterDimensions(2, 3), RasterHeaderDimensions.Read(png.Span));
        Assert.DoesNotContain("sBIT", System.Text.Encoding.ASCII.GetString(png.Span));
        Assert.Equal(raw, owned.ToArray());
        Assert.Equal(original, archiveBytes);
    }

    [Theory]
    [InlineData("folder/plain.txt", false, false)]
    [InlineData("folder/plot.png", true, false)]
    [InlineData("folder/plot.png", false, true)]
    public void RefusesWrongExtensionDirectoryOrDifferentMemberSize(string name, bool directory, bool mismatch)
    {
        var raw = Convert.FromBase64String(NativePng);
        var archive = LocalArchivePreview.Open("fixture.zip", Zip(name, raw));
        var member = Assert.Single(archive.Entries);
        Assert.Equal(LocalArchiveEntryResult.Available, archive.ReadEntry(member.Path, out var owned));
        Assert.False(ArchiveMemberPngPreview.TryPrepare(member with
        { Directory = directory, Size = member.Size + (mismatch ? 1 : 0) }, owned.Span, default, out var result));
        Assert.True(result.IsEmpty);
    }

    [Fact]
    public void OversizedIhdrWithValidInnerAndOuterCrcRefusesBeforeNativeCodec()
    {
        var raw = Convert.FromBase64String(NativePng);
        BinaryPrimitives.WriteUInt32BigEndian(raw.AsSpan(16, 4), 12000);
        BinaryPrimitives.WriteUInt32BigEndian(raw.AsSpan(20, 4), 12000);
        BinaryPrimitives.WriteUInt32BigEndian(raw.AsSpan(29, 4), Crc(raw.AsSpan(12, 17)));
        Assert.Equal(Crc(raw.AsSpan(12, 17)), BinaryPrimitives.ReadUInt32BigEndian(raw.AsSpan(29, 4)));
        var archive = LocalArchivePreview.Open("fixture.zip", Zip("oversized.png", raw));
        var entry = Assert.Single(archive.Entries);
        Assert.Equal(LocalArchiveEntryResult.Available, archive.ReadEntry(entry.Path, out var checkedBytes));
        Assert.Equal(new RasterDimensions(12000, 12000), RasterHeaderDimensions.Read(checkedBytes.Span));
        Assert.Equal(LocalMediaPreviewError.None, LocalMediaPreviewPolicy.Inspect(checkedBytes.Span, "image/png").Error);
        Assert.False(ArchiveMemberPngPreview.TryPrepare(entry, checkedBytes.Span, default, out var rejected));
        Assert.True(rejected.IsEmpty);
    }

    [Fact]
    public void GenuineTallPngWithValidPixelRowsAndCrcsRefusesBeforeWidthOnlyCodec()
    {
        var tall = MakePng(1, 2048);
        var archive = LocalArchivePreview.Open("fixture.zip", Zip("tall.png", tall));
        var member = Assert.Single(archive.Entries);
        Assert.Equal(LocalArchiveEntryResult.Available, archive.ReadEntry(member.Path, out var owned));
        Assert.Equal(new RasterDimensions(1, 2048), RasterHeaderDimensions.Read(owned.Span));
        Assert.True(DocxEmbeddedPngs.TrySanitize(owned.Span, ArchiveMemberPngPreview.MaximumPixels,
            ArchiveMemberPngPreview.MaximumBytes, default, out _, out var width, out var height));
        Assert.Equal((1, 2048), (width, height)); // actual complete valid PNG, not merely a mutated header
        Assert.False(ArchiveMemberPngPreview.TryPrepare(member, owned.Span, default, out var fallback));
        Assert.True(fallback.IsEmpty);

        var wide = MakePng(2048, 1);
        archive = LocalArchivePreview.Open("fixture.zip", Zip("wide.png", wide));
        member = Assert.Single(archive.Entries);
        Assert.Equal(LocalArchiveEntryResult.Available, archive.ReadEntry(member.Path, out owned));
        Assert.True(ArchiveMemberPngPreview.TryPrepare(member, owned.Span, default, out _));
    }

    [Fact]
    public void IncorrectInnerPngCrcStillRefusesWhenOuterZipCrcIsValid()
    {
        var raw = Convert.FromBase64String(NativePng);
        raw[32] ^= 1;
        var archive = LocalArchivePreview.Open("fixture.zip", Zip("corrupt.png", raw));
        var entry = Assert.Single(archive.Entries);
        Assert.Equal(LocalArchiveEntryResult.Available, archive.ReadEntry(entry.Path, out var checkedBytes));
        Assert.Equal(LocalMediaPreviewError.None, LocalMediaPreviewPolicy.Inspect(checkedBytes.Span, "image/png").Error);
        Assert.False(ArchiveMemberPngPreview.TryPrepare(entry, checkedBytes.Span, default, out var rejected));
        Assert.True(rejected.IsEmpty);
    }

    [Fact]
    public void RefusesPngExtensionWithTextAndOversizedOriginalBytes()
    {
        var plain = "ordinary UTF8 member"u8.ToArray();
        var archive = LocalArchivePreview.Open("fixture.zip", Zip("misnamed.png", plain));
        var entry = Assert.Single(archive.Entries);
        Assert.Equal(LocalArchiveEntryResult.Available, archive.ReadEntry(entry.Path, out var owned));
        Assert.False(ArchiveMemberPngPreview.TryPrepare(entry, owned.Span, default, out _));
        var large = new byte[ArchiveMemberPngPreview.MaximumBytes + 1];
        Convert.FromBase64String(NativePng).CopyTo(large, 0);
        archive = LocalArchivePreview.Open("fixture.zip", Zip("large.png", large));
        entry = Assert.Single(archive.Entries);
        Assert.Equal(LocalArchiveEntryResult.Available, archive.ReadEntry(entry.Path, out owned));
        Assert.False(ArchiveMemberPngPreview.TryPrepare(entry, owned.Span, default, out _));
    }

    [Fact]
    public void CancellationRefusesBeforeCanonicalization()
    {
        var raw = Convert.FromBase64String(NativePng);
        var archive = LocalArchivePreview.Open("fixture.zip", Zip("cancel.png", raw));
        var entry = Assert.Single(archive.Entries);
        Assert.Equal(LocalArchiveEntryResult.Available, archive.ReadEntry(entry.Path, out var owned));
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        Assert.Throws<OperationCanceledException>(() =>
            ArchiveMemberPngPreview.TryPrepare(entry, owned.Span, cancellation.Token, out _));
    }

    private static byte[] Zip(string name, byte[] bytes)
    {
        using var output = new MemoryStream();
        using (var zip = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true))
        using (var member = zip.CreateEntry(name, CompressionLevel.Optimal).Open()) member.Write(bytes);
        return output.ToArray();
    }

    private static byte[] MakePng(int width, int height)
    {
        using var output = new MemoryStream();
        output.Write(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 });
        Span<byte> header = stackalloc byte[13];
        header.Clear();
        BinaryPrimitives.WriteUInt32BigEndian(header, (uint)width);
        BinaryPrimitives.WriteUInt32BigEndian(header[4..], (uint)height);
        header[8] = 8;
        WriteChunk(output, "IHDR"u8, header);
        using var compressed = new MemoryStream();
        using (var zlib = new ZLibStream(compressed, CompressionLevel.Fastest, leaveOpen: true))
        {
            var row = new byte[width + 1]; // actual zero-filter grayscale scanline
            for (var y = 0; y < height; y++) zlib.Write(row);
        }
        WriteChunk(output, "IDAT"u8, compressed.ToArray());
        WriteChunk(output, "IEND"u8, []);
        return output.ToArray();
    }

    private static void WriteChunk(Stream target, ReadOnlySpan<byte> type, ReadOnlySpan<byte> data)
    {
        Span<byte> length = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(length, (uint)data.Length);
        target.Write(length);
        var payload = new byte[4 + data.Length];
        type.CopyTo(payload);
        data.CopyTo(payload.AsSpan(4));
        target.Write(payload);
        BinaryPrimitives.WriteUInt32BigEndian(length, Crc(payload));
        target.Write(length);
    }

    private static uint Crc(ReadOnlySpan<byte> bytes)
    {
        var state = uint.MaxValue;
        foreach (var b in bytes)
        {
            state ^= b;
            for (var bit = 0; bit < 8; bit++) state = (state >> 1) ^ ((state & 1) != 0 ? 0xedb88320u : 0);
        }
        return ~state;
    }
}
