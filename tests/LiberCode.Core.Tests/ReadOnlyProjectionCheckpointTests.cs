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
}
