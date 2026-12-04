using LiberCode.Core.Sync;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class ReadOnlyProjectionTests
{
    [Fact]
    public void SnapshotIsImmutableAndReplayBeginsAfterItsOwnWatermark()
    {
        var input = new List<ReadOnlyProjectionRow> { new("a", "initial"), new("b", "removed soon") };
        var snapshot = ReadOnlyProjection.FromSnapshot("fixture:epoch-one", 14, input);
        input[0] = new("a", "caller changed its list");
        input.Clear();

        Reject(snapshot, new(snapshot.Stream, 14, "a", "this sequence is already in the snapshot"),
            ProjectionIncrementDisposition.Stale);
        var changed = new ReadOnlyProjectionIncrement(snapshot.Stream, 15, "a", "updated");
        var first = snapshot.Apply(changed);
        Assert.Equal(ProjectionIncrementDisposition.Applied, first.Disposition);
        Assert.Equal(15, first.Projection.Sequence);
        Assert.Equal("updated", first.Projection.Rows["a"]);
        Reject(first.Projection, changed with { }, ProjectionIncrementDisposition.Duplicate);
        Reject(first.Projection, changed with { Text = "inconsistent" }, ProjectionIncrementDisposition.Conflict);

        var next = first.Projection.Apply(new(snapshot.Stream, 16, "b", null));
        Assert.Equal(ProjectionIncrementDisposition.Applied, next.Disposition);
        Assert.Equal(16, next.Projection.Sequence);
        Assert.False(next.Projection.Rows.ContainsKey("b"));
        Reject(next.Projection, changed, ProjectionIncrementDisposition.Stale);

        Assert.Equal("initial", snapshot.Rows["a"]);
        Assert.Equal("removed soon", snapshot.Rows["b"]);
        Assert.Equal("removed soon", first.Projection.Rows["b"]);
    }

    [Fact]
    public void WrongStreamAndGapsDoNotConsumeSequenceOrApplyRows()
    {
        var snapshot = ReadOnlyProjection.FromSnapshot("fixture:epoch-one", 20, []);
        var future = new ReadOnlyProjectionIncrement(snapshot.Stream, 22, "late", "future");
        Reject(snapshot, future with { Stream = "fixture:epoch-two" }, ProjectionIncrementDisposition.WrongStream);
        Reject(snapshot, future, ProjectionIncrementDisposition.Gap);
        Reject(snapshot, future with { Sequence = 21, Key = " " }, ProjectionIncrementDisposition.InvalidIncrement);
        Assert.Empty(snapshot.Rows);

        var missing = snapshot.Apply(new(snapshot.Stream, 21, "first", "in between")).Projection;
        Assert.Equal(21, missing.Sequence);
        Assert.False(missing.Rows.ContainsKey("late")); // gap did not buffer or apply
        var replayed = missing.Apply(future);
        Assert.Equal(ProjectionIncrementDisposition.Applied, replayed.Disposition);
        Assert.Equal(22, replayed.Projection.Sequence);
        Assert.Equal("future", replayed.Projection.Rows["late"]);
    }

    [Fact]
    public void SnapshotInputAndSequenceLimitFailClosed()
    {
        Assert.Throws<ArgumentException>(() => ReadOnlyProjection.FromSnapshot("  ", 0, []));
        Assert.Throws<ArgumentException>(() => ReadOnlyProjection.FromSnapshot("stream", 0, [new("a", "x"), new("a", "x")]));
        Assert.Throws<ArgumentOutOfRangeException>(() => ReadOnlyProjection.FromSnapshot("stream", -1, []));
        var snapshot = ReadOnlyProjection.FromSnapshot("stream", long.MaxValue - 1, []);
        var final = new ReadOnlyProjectionIncrement("stream", long.MaxValue, "a", "final");
        var result = snapshot.Apply(final);
        Assert.Equal(ProjectionIncrementDisposition.Applied, result.Disposition);
        Reject(result.Projection, final, ProjectionIncrementDisposition.Duplicate);
        Reject(result.Projection, final with { Sequence = long.MinValue }, ProjectionIncrementDisposition.InvalidIncrement);
    }

    private static void Reject(ReadOnlyProjection state, ReadOnlyProjectionIncrement increment,
        ProjectionIncrementDisposition expected)
    {
        var rejection = state.Apply(increment);
        Assert.Equal(expected, rejection.Disposition);
        Assert.Same(state, rejection.Projection);
    }
}
