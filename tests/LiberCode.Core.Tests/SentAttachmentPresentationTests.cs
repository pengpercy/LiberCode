using System.Security.Cryptography;
using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class SentAttachmentPresentationTests : IDisposable
{
    private static readonly byte[] Pixel = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+aY1sAAAAASUVORK5CYII=");
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("libercode-sent-attachment-");
    private string Store => Path.Combine(_root.FullName, "attachments");

    [Fact]
    public void ValidOwnedRasterReportsMetadataAndOpensAtTheStart()
    {
        var attachment = Save("picture.png", "image/png", Pixel);
        var info = SentAttachmentPresentation.Inspect(attachment, Store);
        Assert.Equal(SentAttachmentStatus.Available, info.Status);
        Assert.Equal(attachment.FilePath, info.LocalPath);
        Assert.Equal(Pixel.LongLength, info.SizeBytes);
        Assert.Equal("PNG", info.TypeLabel);
        Assert.True(info.CanPreviewImage);
        Assert.True(SentAttachmentPresentation.TryOpenRaster(attachment, Store, out var image));
        using var opened = Assert.IsType<FileStream>(image);
        Assert.Equal(0, opened.Position);
        using var copy = new MemoryStream();
        opened.CopyTo(copy);
        Assert.Equal(Pixel, copy.ToArray());
    }

    [Fact]
    public void MissingOrMismatchedRasterLeavesAVisibleFileFallbackWithoutReadingOtherPaths()
    {
        var attachment = Save("picture.jpg", "image/jpeg", Pixel);
        var info = SentAttachmentPresentation.Inspect(attachment, Store);
        Assert.Equal(SentAttachmentStatus.Available, info.Status);
        Assert.Equal("JPG", info.TypeLabel);
        Assert.False(SentAttachmentPresentation.TryOpenRaster(attachment, Store, out _));

        File.Delete(attachment.FilePath);
        Assert.Equal(new(SentAttachmentStatus.Missing, null, null, "JPG", false),
            SentAttachmentPresentation.Inspect(attachment, Store));
        Assert.False(SentAttachmentPresentation.TryOpenRaster(attachment, Store, out _));
        Directory.CreateDirectory(attachment.FilePath);
        Assert.Equal(SentAttachmentStatus.Unavailable, SentAttachmentPresentation.Inspect(attachment, Store).Status);
    }

    [Fact]
    public void SvgAndOversizedRastersRemainPlainFiles()
    {
        var svg = Save("graphic.svg", "image/svg+xml", "<svg><script>never execute</script></svg>"u8.ToArray());
        Assert.Equal(SentAttachmentStatus.Available, SentAttachmentPresentation.Inspect(svg, Store).Status);
        Assert.False(SentAttachmentPresentation.Inspect(svg, Store).CanPreviewImage);
        Assert.False(SentAttachmentPresentation.TryOpenRaster(svg, Store, out _));

        var image = Save("large.png", "image/png", Pixel);
        using (var inflate = File.OpenWrite(image.FilePath)) inflate.SetLength(SentAttachmentPresentation.MaximumPreviewBytes + 1L);
        Assert.False(SentAttachmentPresentation.Inspect(image, Store).CanPreviewImage);
        Assert.False(SentAttachmentPresentation.TryOpenRaster(image, Store, out _));
    }

    [Theory]
    [InlineData("https://example.com/file.png")]
    [InlineData("file://other-device/path/image.png")]
    [InlineData("ssh://other-device/path/image.png")]
    [InlineData("//other-device/path/image.png")]
    [InlineData(@"\\other-device\share\image.png")]
    [InlineData("../shared/image.png")]
    public void ForeignOrRelativeAttachmentsAreNeverOpened(string path)
    {
        var attachment = new MessageAttachment("remote.png", "image/png", path);
        var info = SentAttachmentPresentation.Inspect(attachment, Store);
        Assert.Equal(SentAttachmentStatus.NotLocalSnapshot, info.Status);
        Assert.Null(info.LocalPath);
        Assert.False(SentAttachmentPresentation.TryOpenRaster(attachment, Store, out _));
    }

    [Fact]
    public void AbsoluteUnownedFilesAndLinkedCacheEntriesAreNotUsed()
    {
        var valid = Save("picture.png", "image/png", Pixel);
        var outside = Path.Combine(_root.FullName, "private.png");
        File.WriteAllBytes(outside, Pixel);
        Assert.Equal(SentAttachmentStatus.NotLocalSnapshot,
            SentAttachmentPresentation.Inspect(valid with { FilePath = outside }, Store).Status);
        var arbitraryFolder = Directory.CreateDirectory(Path.Combine(Store, "not-hash"));
        var unowned = Path.Combine(arbitraryFolder.FullName, "same.png");
        File.WriteAllBytes(unowned, Pixel);
        Assert.Equal(SentAttachmentStatus.NotLocalSnapshot,
            SentAttachmentPresentation.Inspect(valid with { FilePath = unowned }, Store).Status);

        if (OperatingSystem.IsWindows()) return; // Creating symlinks needs separate OS permission.
        File.Delete(valid.FilePath);
        File.CreateSymbolicLink(valid.FilePath, outside);
        Assert.Equal(SentAttachmentStatus.NotLocalSnapshot, SentAttachmentPresentation.Inspect(valid, Store).Status);
        Assert.False(SentAttachmentPresentation.TryOpenRaster(valid, Store, out _));
    }

    [Theory]
    [InlineData("image/png", SentAttachmentKind.Image)]
    [InlineData("image/svg+xml", SentAttachmentKind.Image)]
    [InlineData(" Audio/OGG; codecs=opus ", SentAttachmentKind.Audio)]
    [InlineData("audio/", SentAttachmentKind.File)]
    [InlineData("audio/mpeg/extra", SentAttachmentKind.File)]
    [InlineData("application/pdf", SentAttachmentKind.File)]
    [InlineData(null, SentAttachmentKind.File)]
    public void MediaKindsDescribeOnlyDeclaredMetadata(string? mime, SentAttachmentKind expected) =>
        Assert.Equal(expected, SentAttachmentPresentation.Classify(mime));

    [Fact]
    public void AudioMetadataNeverAddsRasterCapabilityAndMissingAudioStillHasAnAudioKind()
    {
        var audio = Save("voice.wav", "audio/wav", Pixel);
        Assert.Equal(SentAttachmentKind.Audio, SentAttachmentPresentation.Classify(audio.MimeType));
        var local = SentAttachmentPresentation.Inspect(audio, Store);
        Assert.Equal(SentAttachmentStatus.Available, local.Status);
        Assert.False(local.CanPreviewImage);
        Assert.False(SentAttachmentPresentation.TryOpenRaster(audio, Store, out _));

        File.Delete(audio.FilePath);
        Assert.Equal(SentAttachmentStatus.Missing, SentAttachmentPresentation.Inspect(audio, Store).Status);
        Assert.Equal(SentAttachmentKind.Audio, SentAttachmentPresentation.Classify(audio.MimeType));
        var foreign = audio with { FilePath = "https://example.invalid/voice.wav" };
        Assert.Null(SentAttachmentPresentation.Inspect(foreign, Store).LocalPath);
    }

    private MessageAttachment Save(string name, string mime, byte[] bytes)
    {
        var hash = Convert.ToHexString(SHA256.HashData(bytes));
        var folder = Directory.CreateDirectory(Path.Combine(Store, hash));
        var path = Path.Combine(folder.FullName, name);
        File.WriteAllBytes(path, bytes);
        return new(name, mime, path);
    }

    public void Dispose() => _root.Delete(recursive: true);
}
