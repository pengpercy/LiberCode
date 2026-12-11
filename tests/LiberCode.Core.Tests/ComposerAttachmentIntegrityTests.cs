using System.Security.Cryptography;
using LiberCode.Core.Persistence;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class ComposerAttachmentIntegrityTests
{
    [Fact]
    public async Task CancellingADraftAbortsEveryAttachmentCheckForThatDraftOnly()
    {
        var type = typeof(ComposerQueueFiles).Assembly.GetType("LiberCode.Core.Orchestration.ComposerDraftOperations");
        Assert.True(type is not null, "Composer operations are independently cancellable per draft.");
        var owner = Activator.CreateInstance(type!)!;
        var begin = type!.GetMethod("Begin")!;
        var cancel = type.GetMethod("CancelAsync")!;
        IDisposable Start(string key) => (IDisposable)begin.Invoke(owner, [key, CancellationToken.None])!;
        CancellationToken Token(IDisposable operation) =>
            (CancellationToken)operation.GetType().GetProperty("Token")!.GetValue(operation)!;
        Task Cancel(string key) => (Task)cancel.Invoke(owner, [key])!;

        using var first = Start("draft-A");
        using var second = Start("draft-A");
        using var other = Start("draft-B");
        var firstToken = Token(first);
        var secondToken = Token(second);
        var otherToken = Token(other);
        using var disposeFromCallback = secondToken.Register(second.Dispose);

        await Cancel("draft-A");
        Assert.True(firstToken.IsCancellationRequested);
        Assert.True(secondToken.IsCancellationRequested);
        Assert.False(otherToken.IsCancellationRequested);

        using var nextVisit = Start("draft-A");
        first.Dispose();
        var nextToken = Token(nextVisit);
        Assert.False(nextToken.IsCancellationRequested);
        await Cancel("draft-A");
        Assert.True(nextToken.IsCancellationRequested);
        Assert.False(otherToken.IsCancellationRequested);
    }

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
