using System.Security.Cryptography;
using LiberCode.Core.Persistence;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class SentAttachmentStoreTests : IDisposable
{
    private readonly DirectoryInfo _fixture = Directory.CreateTempSubdirectory("libercode-sent-attachment-store-");
    private string Store => Path.Combine(_fixture.FullName, "sent");

    [Theory]
    [InlineData("report.pdf", "report.pdf")]
    [InlineData("we\"ird\n.pdf", "we_ird_.pdf")]
    [InlineData("收据-2026.pdf", "收据-2026.pdf")]
    public async Task StoresPortableSnapshotNamesWithoutChangingDisplayMetadata(string name, string expectedName)
    {
        byte[] payload = [1, 2, 3];
        var item = Descriptor(name, payload);
        using var source = new MemoryStream(payload);
        var stored = await SentAttachmentStore.PersistAsync(Store, item, source, CancellationToken.None);
        Assert.Equal(Path.Combine(Store, item.Hash, expectedName), stored.FilePath);
        Assert.Equal(name, stored.Name);
        Assert.Equal(item.MimeType, stored.MimeType);
        Assert.Equal(payload, await File.ReadAllBytesAsync(stored.FilePath));
        Assert.Equal(stored.FilePath, Assert.Single(Directory.EnumerateFiles(Path.Combine(Store, item.Hash))));
    }

    [Fact]
    public async Task EqualLengthOnDiskIsNotEnoughAndCleanSourceRepairsTheExistingSnapshot()
    {
        byte[] expected = [1, 2, 3];
        var item = Descriptor(@"C:\workspace\example,2026:1.bin", expected);
        using var first = new MemoryStream(expected);
        var stored = await SentAttachmentStore.PersistAsync(Store, item, first, CancellationToken.None);
        Assert.Equal(item.Name, stored.Name);
        Assert.Equal(item.MimeType, stored.MimeType);
        Assert.Equal(Path.Combine(Store, item.Hash, "example_2026_1.bin"), stored.FilePath);
        await File.WriteAllBytesAsync(stored.FilePath, [3, 2, 1]);

        using var correct = new MemoryStream(expected);
        await SentAttachmentStore.PersistAsync(Store, item, correct, CancellationToken.None);
        Assert.Equal(expected, await File.ReadAllBytesAsync(stored.FilePath));
        Assert.Equal(stored.FilePath, Assert.Single(Directory.EnumerateFiles(Path.GetDirectoryName(stored.FilePath)!)));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(6)]
    public async Task MismatchedSourceNeverDestroysPreviouslyVerifiedCopy(int badLength)
    {
        byte[] expected = [1, 2, 3];
        var item = Descriptor("evidence.bin", expected);
        using var first = new MemoryStream(expected);
        var stored = await SentAttachmentStore.PersistAsync(Store, item, first, CancellationToken.None);
        using var wrongSource = new MemoryStream(new byte[badLength]);
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            SentAttachmentStore.PersistAsync(Store, item, wrongSource, CancellationToken.None));

        Assert.Equal(expected, await File.ReadAllBytesAsync(stored.FilePath));
        Assert.Equal(stored.FilePath, Assert.Single(Directory.EnumerateFiles(Path.GetDirectoryName(stored.FilePath)!)));
    }

    [Fact]
    public async Task LinkedDestinationIsNotFollowedOrReplaced()
    {
        if (OperatingSystem.IsWindows()) return; // Symlink creation requires separate privileges.
        byte[] expected = [1, 2, 3];
        var item = Descriptor("evidence.bin", expected);
        var outside = Path.Combine(_fixture.FullName, "separate-file");
        await File.WriteAllBytesAsync(outside, [8, 9]);
        var hashFolder = Directory.CreateDirectory(Path.Combine(Store, item.Hash));
        var linked = Path.Combine(hashFolder.FullName, "evidence.bin");
        File.CreateSymbolicLink(linked, outside);

        using var bytes = new MemoryStream(expected);
        await Assert.ThrowsAsync<IOException>(() => SentAttachmentStore.PersistAsync(Store, item, bytes, CancellationToken.None));
        Assert.Equal(new byte[] { 8, 9 }, await File.ReadAllBytesAsync(outside));
        Assert.Equal(outside, new FileInfo(linked).LinkTarget);
        Assert.Equal(linked, Assert.Single(Directory.EnumerateFiles(hashFolder.FullName)));
    }

    [Fact]
    public async Task CancellationBeforePublicationLeavesNoStagingOrFinalFiles()
    {
        var item = Descriptor("cancelled.bin", [1, 2, 3]);
        using var ct = new CancellationTokenSource();
        using var source = new CancelOnRead(ct);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => SentAttachmentStore.PersistAsync(Store, item, source, ct.Token));
        Assert.Empty(Directory.EnumerateFiles(Path.Combine(Store, item.Hash)));
    }

    private static ComposerQueueAttachment Descriptor(string name, byte[] bytes) =>
        new(Convert.ToHexString(SHA256.HashData(bytes)), name, "application/octet-stream", bytes.Length);

    public void Dispose() => _fixture.Delete(recursive: true);

    private sealed class CancelOnRead(CancellationTokenSource cancellation) : MemoryStream(new byte[] { 1, 2, 3 })
    {
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            cancellation.Cancel();
            return ValueTask.FromCanceled<int>(cancellationToken);
        }
    }
}
