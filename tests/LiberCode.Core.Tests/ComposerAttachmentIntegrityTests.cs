using System.Security.Cryptography;
using LiberCode.Core.Persistence;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class ComposerAttachmentIntegrityTests
{
    [Fact]
    public async Task DistinguishesUnavailableSnapshotFromMetadataLengthAndChecksumCorruption()
    {
        var temporary = Directory.CreateTempSubdirectory("lc-attachment-integrity-");
        try
        {
            var cache = new ComposerQueueFiles(temporary.FullName);
            byte[] bytes = [1, 2, 3];
            var item = new ComposerQueueAttachment(Convert.ToHexString(SHA256.HashData(bytes)), "fixture.bin", "application/octet-stream", bytes.Length);
            var path = cache.PathFor(item);

            Assert.Equal(AttachmentSnapshotStatus.Unavailable, cache.Inspect(item));
            Assert.Equal(AttachmentSnapshotStatus.Unavailable, await cache.VerifyIntegrityAsync(item, CancellationToken.None));

            await cache.SaveAsync(item, new MemoryStream(bytes), CancellationToken.None);
            Assert.Equal(AttachmentSnapshotStatus.Available, cache.Inspect(item));
            Assert.True(await cache.VerifyAsync(item, CancellationToken.None));

            await File.WriteAllBytesAsync(path, [4, 5, 6]);
            Assert.Equal(AttachmentSnapshotStatus.Available, cache.Inspect(item)); // Same-size corruption takes a checksum.
            Assert.Equal(AttachmentSnapshotStatus.Corrupt, await cache.VerifyIntegrityAsync(item, CancellationToken.None));
            Assert.False(await cache.VerifyAsync(item, CancellationToken.None));

            await File.WriteAllBytesAsync(path, [4]);
            Assert.Equal(AttachmentSnapshotStatus.Corrupt, cache.Inspect(item));
            Assert.Equal(AttachmentSnapshotStatus.Corrupt, await cache.VerifyIntegrityAsync(item, CancellationToken.None));
            Assert.Equal(AttachmentSnapshotStatus.Corrupt, cache.Inspect(item with { Hash = "invalid" }));

            File.Delete(path);
            Directory.CreateDirectory(path);
            Assert.Equal(AttachmentSnapshotStatus.Unavailable, cache.Inspect(item));
        }
        finally { temporary.Delete(recursive: true); }
    }
}
