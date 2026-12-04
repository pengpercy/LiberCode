using LiberCode.Contracts;
using LiberCode.Core.Sync;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class ReadOnlyReplayAcceptanceTests
{
    private const string Stream = "fixture:offline";
    private static readonly ReadOnlySyncVersionResult Version = ReadOnlySyncVersionNegotiation.Negotiate([1, 2], [2]);
    private static readonly ReadOnlyProjectionIncrement Receipt = Event(11, "verified checkpoint");

    [Fact]
    public void RestoredCheckpointAcceptsLatestExactDuplicateAndContiguousSuffix()
    {
        var prior = Reopen();
        var fetches = 0;
        var result = Resume(prior, floor: 11, head: 13, () =>
        {
            fetches++;
            return [Receipt with { }, Event(12, "first"), Event(13, "last")];
        });
        Assert.Equal(ReadOnlyReplayDisposition.Replay, result.Plan);
        Assert.Equal(1, fetches);
        var batch = Assert.IsType<ProjectionReplayResult>(result.Batch);
        Assert.Equal(ProjectionReplayDisposition.Complete, batch.Disposition);
        var latest = Assert.IsType<ReadOnlyProjection>(batch.Projection);
        Assert.Equal(13, latest.Sequence);
        Assert.Equal("last", latest.Rows["row"]);
        Assert.Equal(Event(13, "last"), latest.CaptureCheckpoint().LatestReplay);
        Assert.Equal(ReadOnlyReplayDisposition.CaughtUp,
            Resume(latest, floor: 11, head: 13, BatchMustNotRun).Plan);
        CheckOriginal(prior);
    }

    [Theory]
    [InlineData(true, ProjectionReplayDisposition.SnapshotRequired, ProjectionIncrementDisposition.Gap)]
    [InlineData(false, ProjectionReplayDisposition.InvalidBatch, ProjectionIncrementDisposition.Stale)]
    public void ReorderedReplayDoesNotPublishAValidPrefix(bool gapFirst, ProjectionReplayDisposition failure,
        ProjectionIncrementDisposition incrementFailure)
    {
        var prior = Reopen();
        var result = Resume(prior, floor: 11, head: 14, () =>
            [Receipt with { }, Event(12, "would change"), gapFirst ? Event(14, "early") : Receipt, Event(13, "later")]);
        Assert.Equal(ReadOnlyReplayDisposition.Replay, result.Plan);
        var batch = Assert.IsType<ProjectionReplayResult>(result.Batch);
        Assert.Equal(failure, batch.Disposition);
        Assert.Equal(incrementFailure, batch.IncrementDisposition);
        Assert.Equal(2, batch.FailedIndex);
        Assert.Null(batch.Projection);
        CheckOriginal(prior);
    }

    [Fact]
    public void ExpiredFutureOrInvalidRetentionWindowCannotRequestOrCommitAReplayBatch()
    {
        var prior = Reopen();
        var expired = Resume(prior, floor: 12, head: 14, BatchMustNotRun);
        Assert.Equal(ReadOnlyReplayDisposition.SnapshotRequired, expired.Plan);
        Assert.Null(expired.Batch);
        var future = Resume(prior, floor: 8, head: 10, BatchMustNotRun);
        Assert.Equal(ReadOnlyReplayDisposition.SnapshotRequired, future.Plan);
        Assert.Null(future.Batch);
        Assert.Throws<ArgumentOutOfRangeException>(() => Resume(prior, floor: 15, head: 14, BatchMustNotRun));
        Assert.Throws<ArgumentOutOfRangeException>(() => Resume(prior, floor: -1, head: 14, BatchMustNotRun));
        CheckOriginal(prior);

        // Recovery uses the atomic snapshot's own 13, not an earlier planning
        // head of 14. Only the event after the fresh snapshot is applied.
        var fresh = prior.ReplaceSnapshot(Stream, 13, [new("row", "fresh snapshot")], Version.Version);
        Assert.Equal(ProjectionSnapshotDisposition.Replaced, fresh.Disposition);
        Assert.Equal(13, fresh.Projection.Sequence);
        Assert.Null(fresh.Projection.CaptureCheckpoint().LatestReplay);
        var resumed = Resume(fresh.Projection, floor: 12, head: 14, () => [Event(14, "after snapshot")]);
        Assert.Equal(ReadOnlyReplayDisposition.Replay, resumed.Plan);
        var batch = Assert.IsType<ProjectionReplayResult>(resumed.Batch);
        Assert.Equal(ProjectionReplayDisposition.Complete, batch.Disposition);
        var latest = Assert.IsType<ReadOnlyProjection>(batch.Projection);
        Assert.Equal(14, latest.Sequence);
        Assert.Equal("after snapshot", latest.Rows["row"]);
    }

    // This is a fixture-only reader dispatch, not a network/replay API.
    private static (ReadOnlyReplayDisposition Plan, ProjectionReplayResult? Batch) Resume(
        ReadOnlyProjection current, long floor, long head, Func<IReadOnlyList<ReadOnlyProjectionIncrement>> pretendRead)
    {
        var plan = ReadOnlyReplay.Plan(current.Sequence, floor, head);
        return (plan, plan == ReadOnlyReplayDisposition.Replay ? current.ReplayBatch(pretendRead()) : null);
    }

    private static IReadOnlyList<ReadOnlyProjectionIncrement> BatchMustNotRun() =>
        throw new InvalidOperationException("This fixture must not request any replay data.");

    private static ReadOnlyProjection Reopen()
    {
        var initial = ReadOnlyProjection.FromSnapshot(Stream, 10, [new("row", "initial")], Version);
        var checkpoint = initial.Apply(Receipt).Projection.CaptureCheckpoint();
        return ReadOnlyProjection.RestoreCheckpoint(Stream, checkpoint, Version);
    }

    private static ReadOnlyProjectionIncrement Event(long sequence, string text) =>
        new(Stream, sequence, "row", text, Version.Version);

    private static void CheckOriginal(ReadOnlyProjection prior)
    {
        Assert.Equal(11, prior.Sequence);
        Assert.Equal("verified checkpoint", Assert.Single(prior.Rows).Value);
        Assert.Equal(Receipt, prior.CaptureCheckpoint().LatestReplay);
    }
}
