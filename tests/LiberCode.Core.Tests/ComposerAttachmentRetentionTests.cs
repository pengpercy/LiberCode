using System.Security.Cryptography;
using LiberCode.Core.Persistence;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class ComposerAttachmentRetentionTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CancellingPartiallyWrittenPrepareRemovesStagingWithoutReplacingExistingSnapshot(bool existing)
    {
        var root = Directory.CreateTempSubdirectory("lc-attachment-prepare-cancel-");
        try
        {
            byte[] data = [1, 2, 3];
            var item = Describe(data);
            var cache = new ComposerQueueFiles(root.FullName);
            if (existing) await cache.SaveAsync(item, new MemoryStream(data), CancellationToken.None);

            using var cancellation = new CancellationTokenSource();
            using var source = new CancelAfterChunkStream(data);
            var preparing = cache.SaveAsync(item, source, cancellation.Token);
            try
            {
                await source.WaitingForSecondRead.Task.WaitAsync(TimeSpan.FromSeconds(5));
                Assert.Single(Directory.EnumerateFiles(root.FullName, "*.tmp"));
            }
            finally { cancellation.Cancel(); }
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => preparing);
            Assert.Empty(Directory.EnumerateFiles(root.FullName, "*.tmp"));
            Assert.Equal(existing, cache.Exists(item));
            if (existing) Assert.Equal(data, await File.ReadAllBytesAsync(cache.PathFor(item)));
        }
        finally { root.Delete(recursive: true); }
    }

    [Fact]
    public async Task SweepRetainsFreshOrSharedPreparedCopiesAndSkipsForeignTemporaryFiles()
    {
        var root = Directory.CreateTempSubdirectory("lc-attachment-sweep-");
        try
        {
            var cache = new ComposerQueueFiles(root.FullName);
            var cutoff = DateTimeOffset.UtcNow.AddDays(-1);
            var fresh = await Save([1], cutoff.AddHours(1));
            var aged = await Save([2], cutoff.AddHours(-1));
            var referenced = await Save([3], cutoff.AddHours(-1));
            var crashedStaging = WriteOther("." + Guid.NewGuid().ToString("N") + ".tmp");
            var foreignTemporary = WriteOther(".user-backup.tmp");
            var foreignOrdinary = WriteOther("draft-notes.txt");

            cache.Sweep(new HashSet<string>(StringComparer.Ordinal) { referenced.Hash }, cutoff);

            Assert.False(File.Exists(cache.PathFor(aged)));
            Assert.False(File.Exists(crashedStaging));
            Assert.True(cache.Exists(fresh));
            Assert.True(cache.Exists(referenced));
            Assert.True(File.Exists(foreignTemporary));
            Assert.True(File.Exists(foreignOrdinary));

            async Task<ComposerQueueAttachment> Save(byte[] data, DateTimeOffset modified)
            {
                var item = Describe(data);
                await cache.SaveAsync(item, new MemoryStream(data), CancellationToken.None);
                File.SetLastWriteTimeUtc(cache.PathFor(item), modified.UtcDateTime);
                return item;
            }

            string WriteOther(string name)
            {
                var path = Path.Combine(root.FullName, name);
                File.WriteAllText(path, "fixture");
                File.SetLastWriteTimeUtc(path, cutoff.AddHours(-1).UtcDateTime);
                return path;
            }
        }
        finally { root.Delete(recursive: true); }
    }

    private static ComposerQueueAttachment Describe(byte[] data) =>
        new(Convert.ToHexString(SHA256.HashData(data)), "fixture.bin", "application/octet-stream", data.Length);

    private sealed class CancelAfterChunkStream(byte[] bytes) : MemoryStream(bytes)
    {
        public TaskCompletionSource WaitingForSecondRead { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
        {
            if (Position == 0) return await base.ReadAsync(buffer[..1], ct);
            WaitingForSecondRead.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, ct);
            return 0;
        }
    }
}
