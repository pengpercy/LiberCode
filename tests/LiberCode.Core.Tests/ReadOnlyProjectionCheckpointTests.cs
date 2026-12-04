using LiberCode.Contracts;
using LiberCode.Core.Sync;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class ReadOnlyProjectionCheckpointTests
{
    [Fact]
    public void SnapshotWithoutReplayReceiptDoesNotInventADuplicateAfterReopen()
    {
        const string stream = "fixture:epoch";
        var original = ReadOnlyProjection.FromSnapshot(stream, 41, [new("z", "other"), new("a", "saved snapshot")]);
        var checkpoint = original.CaptureCheckpoint();
        Assert.Equal(new[] { "a", "z" }, checkpoint.Rows.Select(row => row.Key).ToArray());
        Assert.Null(checkpoint.LatestReplay);

        var reopened = ReadOnlyProjection.RestoreCheckpoint(stream, checkpoint);
        var observed = reopened.Apply(new(stream, 41, "a", "saved snapshot"));
        Assert.Equal(ProjectionIncrementDisposition.Stale, observed.Disposition);
        Assert.Same(reopened, observed.Projection);
        Assert.Equal("saved snapshot", reopened.Rows["a"]);
        Assert.Equal(41, reopened.Sequence);
    }

    [Theory]
    [InlineData("updated")]
    [InlineData("")]
    [InlineData(null)]
    public void ReopenedReplayCheckpointRecognizesTheLatestExactDuplicateWithoutLosingData(string? value)
    {
        const string stream = "fixture:epoch";
        var snapshot = ReadOnlyProjection.FromSnapshot(stream, 41, [new("a", "initial"), new("z", "unrelated")]);
        var latest = new ReadOnlyProjectionIncrement(stream, 42, "a", value);
        var applied = snapshot.Apply(latest);
        Assert.Equal(ProjectionIncrementDisposition.Applied, applied.Disposition);
        var checkpoint = applied.Projection.CaptureCheckpoint();
        Assert.Equal(latest, checkpoint.LatestReplay);
        // Simulate an offline reopen without using the original projection.
        var reopened = ReadOnlyProjection.RestoreCheckpoint(stream, checkpoint);

        var duplicate = reopened.Apply(new(stream, 42, "a", value));
        Assert.Equal(ProjectionIncrementDisposition.Duplicate, duplicate.Disposition);
        Assert.Same(reopened, duplicate.Projection);
        Assert.Equal(42, reopened.Sequence);
        Assert.Equal("unrelated", reopened.Rows["z"]);
        if (value is null) Assert.False(reopened.Rows.ContainsKey("a"));
        else Assert.Equal(value, reopened.Rows["a"]);

        var conflict = reopened.Apply(latest with { Text = "not the saved change" });
        Assert.Equal(ProjectionIncrementDisposition.Conflict, conflict.Disposition);
        Assert.Same(reopened, conflict.Projection);
        var next = reopened.Apply(new(stream, 43, "b", "next contiguous event"));
        Assert.Equal(ProjectionIncrementDisposition.Applied, next.Disposition);
        Assert.Equal("next contiguous event", next.Projection.Rows["b"]);
        Assert.Equal("initial", snapshot.Rows["a"]);
        Assert.False(reopened.Rows.ContainsKey("b"));
    }

    [Fact]
    public void WrongEpochAndInconsistentReceiptOrRowsCannotBeReopened()
    {
        const string stream = "fixture:epoch";
        var applied = ReadOnlyProjection.FromSnapshot(stream, 1, []).Apply(new(stream, 2, "a", "kept")).Projection;
        var saved = applied.CaptureCheckpoint();
        var receipt = Assert.IsType<ReadOnlyProjectionIncrement>(saved.LatestReplay);

        Assert.Throws<ArgumentException>(() => ReadOnlyProjection.RestoreCheckpoint("fixture:other", saved));
        Assert.Throws<ArgumentException>(() => ReadOnlyProjection.RestoreCheckpoint(stream, saved with { Rows = default }));
        Assert.Throws<ArgumentException>(() => ReadOnlyProjection.RestoreCheckpoint(stream, saved with { LatestReplay = receipt with { Sequence = 1 } }));
        Assert.Throws<ArgumentException>(() => ReadOnlyProjection.RestoreCheckpoint(stream, saved with { LatestReplay = receipt with { Stream = "fixture:other" } }));
        Assert.Throws<ArgumentException>(() => ReadOnlyProjection.RestoreCheckpoint(stream, saved with { Rows = [new("a", "forged text")] }));
        Assert.Throws<ArgumentException>(() => ReadOnlyProjection.RestoreCheckpoint(stream, saved with { LatestReplay = receipt with { Text = null } }));
        Assert.Equal("kept", applied.Rows["a"]);
    }

    [Fact]
    public void NegotiatedVersionCannotBeInterchangedAtRestoreOrIncrementBoundaries()
    {
        const string stream = "fixture:versioned";
        var v1 = ReadOnlySyncVersionNegotiation.Negotiate([1], [1, 2]);
        var v2 = ReadOnlySyncVersionNegotiation.Negotiate([1, 2], [1, 2]);
        var snapshot = ReadOnlyProjection.FromSnapshot(stream, 12, [new("a", "initial")], v2);
        var increment = new ReadOnlyProjectionIncrement(stream, 13, "a", "kept", v2.Version);
        var updated = snapshot.Apply(increment).Projection;
        var checkpoint = updated.CaptureCheckpoint();
        Assert.Equal(2, checkpoint.ProtocolVersion);
        Assert.Equal(increment, checkpoint.LatestReplay);
        Assert.Throws<ArgumentException>(() => ReadOnlyProjection.RestoreCheckpoint(stream, checkpoint, v1));
        Assert.Throws<ArgumentException>(() => ReadOnlyProjection.RestoreCheckpoint(stream, checkpoint));
        Assert.Throws<ArgumentException>(() => ReadOnlyProjection.RestoreCheckpoint(stream,
            checkpoint with { LatestReplay = increment with { ProtocolVersion = 1 } }, v2));

        var restored = ReadOnlyProjection.RestoreCheckpoint(stream, checkpoint, v2);
        foreach (var foreign in new[] { increment with { ProtocolVersion = 1 }, increment with { ProtocolVersion = null },
            increment with { ProtocolVersion = 1, Sequence = 14, Text = "not applied" } })
        {
            var rejected = restored.Apply(foreign);
            Assert.Equal(ProjectionIncrementDisposition.WrongProtocolVersion, rejected.Disposition);
            Assert.Same(restored, rejected.Projection);
        }
        var duplicate = restored.Apply(increment with { });
        Assert.Equal(ProjectionIncrementDisposition.Duplicate, duplicate.Disposition);
        Assert.Same(restored, duplicate.Projection);
        var unchanged = duplicate.Projection.CaptureCheckpoint();
        Assert.Equal(checkpoint.ProtocolVersion, unchanged.ProtocolVersion);
        Assert.Equal(checkpoint.Sequence, unchanged.Sequence);
        Assert.Equal(checkpoint.LatestReplay, unchanged.LatestReplay);
        Assert.Equal(checkpoint.Rows.ToArray(), unchanged.Rows.ToArray());

        var next = restored.Apply(increment with { Sequence = 14, Text = "next" });
        Assert.Equal(ProjectionIncrementDisposition.Applied, next.Disposition);
        Assert.Equal(v2.Version, next.Projection.ProtocolVersion);
    }

    [Fact]
    public void VersionlessOrUnnegotiatedStateCannotBePromotedImplicitly()
    {
        const string stream = "fixture:local";
        var original = ReadOnlyProjection.FromSnapshot(stream, 1, []);
        var version = ReadOnlySyncVersionNegotiation.Negotiate([1], [1]);
        var failed = ReadOnlySyncVersionNegotiation.Negotiate([1], [2]);
        Assert.Throws<ArgumentException>(() => ReadOnlyProjection.RestoreCheckpoint(stream, original.CaptureCheckpoint(), version));
        Assert.Throws<ArgumentException>(() => ReadOnlyProjection.FromSnapshot(stream, 1, [], failed));
        Assert.Throws<ArgumentException>(() => ReadOnlyProjection.RestoreCheckpoint(stream, original.CaptureCheckpoint(), default));
        var foreign = original.Apply(new(stream, 2, "key", "unrecognized", 1));
        Assert.Equal(ProjectionIncrementDisposition.WrongProtocolVersion, foreign.Disposition);
        Assert.Same(original, foreign.Projection);
    }
}
