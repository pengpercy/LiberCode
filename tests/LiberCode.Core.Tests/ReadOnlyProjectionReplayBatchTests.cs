using LiberCode.Contracts;
using LiberCode.Core.Sync;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class ReadOnlyProjectionReplayBatchTests
{
    private const string Stream = "fixture:read-only";
    private static readonly ReadOnlySyncVersionResult Version = ReadOnlySyncVersionNegotiation.Negotiate([2], [1, 2]);

    [Theory]
    [InlineData(false, 0)]
    [InlineData(true, 2)]
    public void GappedRestartRequiresFreshSnapshotAndDoesNotReturnAValidPartialPrefix(bool applyPrefix, int failedIndex)
    {
        var prior = Snapshot(10).Apply(new(Stream, 11, "saved", "checkpoint", Version.Version)).Projection;
        var checkpoint = prior.CaptureCheckpoint();
        var restored = ReadOnlyProjection.RestoreCheckpoint(Stream, checkpoint, Version);
        var prefix = new ReadOnlyProjectionIncrement(Stream, 12, "saved", "would change", Version.Version);
        var gap = new ReadOnlyProjectionIncrement(Stream, 14, "after-gap", "unavailable", Version.Version);
        var rejected = restored.ReplayBatch(applyPrefix ? [prefix, prefix, gap] : [gap]);

        Assert.Equal(ProjectionReplayDisposition.SnapshotRequired, rejected.Disposition);
        Assert.Equal(ProjectionIncrementDisposition.Gap, rejected.IncrementDisposition);
        Assert.Equal(failedIndex, rejected.FailedIndex);
        Assert.Null(rejected.Projection);
        Assert.Equal(11, restored.Sequence);
        Assert.Equal("checkpoint", restored.Rows["saved"]);
        Assert.False(restored.Rows.ContainsKey("after-gap"));
        Assert.Equal(checkpoint.LatestReplay, restored.CaptureCheckpoint().LatestReplay);

        var fetched = Snapshot(14);
        var recovered = fetched.ReplayBatch([new(Stream, 15, "after-gap", "fresh", Version.Version)]);
        Assert.Equal(ProjectionReplayDisposition.Complete, recovered.Disposition);
        var current = Assert.IsType<ReadOnlyProjection>(recovered.Projection);
        Assert.Equal(15, current.Sequence);
        Assert.Equal("fresh", current.Rows["after-gap"]);
    }

    [Fact]
    public void CompleteBatchCanContainAnExactCheckpointDuplicateButNotAForeignReceipt()
    {
        var receipt = new ReadOnlyProjectionIncrement(Stream, 11, "saved", "checkpoint", Version.Version);
        var persisted = Snapshot(10).Apply(receipt).Projection.CaptureCheckpoint();
        var restored = ReadOnlyProjection.RestoreCheckpoint(Stream, persisted, Version);
        var next = new ReadOnlyProjectionIncrement(Stream, 12, "saved", null, Version.Version);

        var wrong = restored.ReplayBatch([next, next with { ProtocolVersion = 1 }]);
        Assert.Equal(ProjectionReplayDisposition.InvalidBatch, wrong.Disposition);
        Assert.Equal(ProjectionIncrementDisposition.WrongProtocolVersion, wrong.IncrementDisposition);
        Assert.Null(wrong.Projection);
        Assert.Equal(11, restored.Sequence);
        Assert.Equal("checkpoint", restored.Rows["saved"]);

        var replayed = restored.ReplayBatch([receipt with { }, next, next with { }]);
        Assert.Equal(ProjectionReplayDisposition.Complete, replayed.Disposition);
        var current = Assert.IsType<ReadOnlyProjection>(replayed.Projection);
        Assert.Equal(12, current.Sequence);
        Assert.False(current.Rows.ContainsKey("saved"));
        Assert.Equal(next, current.CaptureCheckpoint().LatestReplay);
    }

    [Fact]
    public void OversizedBatchDoesNotAdvanceAnOfflineCheckpoint()
    {
        var snapshot = Snapshot(10);
        var increments = Enumerable.Range(11, ReadOnlyProjection.MaximumReplayBatch + 1)
            .Select(sequence => new ReadOnlyProjectionIncrement(Stream, sequence, "saved", "new", Version.Version))
            .ToArray();
        var rejected = snapshot.ReplayBatch(increments);
        Assert.Equal(ProjectionReplayDisposition.LimitExceeded, rejected.Disposition);
        Assert.Null(rejected.Projection);
        Assert.Equal(10, snapshot.Sequence);
        Assert.Equal("initial", snapshot.Rows["saved"]);
    }

    private static ReadOnlyProjection Snapshot(long sequence) =>
        ReadOnlyProjection.FromSnapshot(Stream, sequence, [new("saved", "initial")], Version);
}
