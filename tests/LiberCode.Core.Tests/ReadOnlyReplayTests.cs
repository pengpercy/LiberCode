using LiberCode.Contracts;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class ReadOnlyReplayTests
{
    [Theory]
    [InlineData(null, 12L, 23L, ReadOnlyReplayDisposition.SnapshotRequired)]
    [InlineData(-1L, 12L, 23L, ReadOnlyReplayDisposition.InvalidCursor)]
    [InlineData(long.MinValue, 0L, 0L, ReadOnlyReplayDisposition.InvalidCursor)]
    [InlineData(11L, 12L, 23L, ReadOnlyReplayDisposition.SnapshotRequired)]
    [InlineData(12L, 12L, 23L, ReadOnlyReplayDisposition.Replay)]
    [InlineData(22L, 12L, 23L, ReadOnlyReplayDisposition.Replay)]
    [InlineData(23L, 12L, 23L, ReadOnlyReplayDisposition.CaughtUp)]
    [InlineData(24L, 12L, 23L, ReadOnlyReplayDisposition.SnapshotRequired)]
    [InlineData(null, 0L, 0L, ReadOnlyReplayDisposition.SnapshotRequired)]
    [InlineData(0L, 0L, 0L, ReadOnlyReplayDisposition.CaughtUp)]
    [InlineData(0L, 1L, 1L, ReadOnlyReplayDisposition.SnapshotRequired)]
    [InlineData(1L, 1L, 1L, ReadOnlyReplayDisposition.CaughtUp)]
    [InlineData(long.MaxValue - 1, long.MaxValue - 1, long.MaxValue, ReadOnlyReplayDisposition.Replay)]
    [InlineData(long.MaxValue, long.MaxValue, long.MaxValue, ReadOnlyReplayDisposition.CaughtUp)]
    public void PlansExclusiveResumeWithoutTreatingMissingAsZero(long? cursor, long floor, long head, ReadOnlyReplayDisposition expected)
        => Assert.Equal(expected, ReadOnlyReplay.Plan(cursor, floor, head));

    [Theory]
    [InlineData(-1L, 2L)]
    [InlineData(0L, -1L)]
    [InlineData(3L, 2L)]
    public void RejectsAnInvertedOrNegativeServerRetentionWindow(long floor, long head)
        => Assert.Throws<ArgumentOutOfRangeException>(() => ReadOnlyReplay.Plan(null, floor, head));
}
