namespace LiberCode.Contracts;

public enum ReadOnlyReplayDisposition
{
    SnapshotRequired,
    Replay,
    CaughtUp,
    InvalidCursor,
}

/// <summary>A pure resume decision for a single read-only projection stream.</summary>
/// <remarks>
/// A previously applied snapshot resumes <em>after</em> its snapshot sequence. The replay floor
/// is the oldest cursor from which the stream can guarantee a complete replay, not its first
/// retained event. Sequence numbers may have gaps in a filtered stream.
/// Callers must already have identified and authorized the same stream and sequence space.
/// A snapshot must carry the sequence of its own atomic projection read, not the planning head.
/// </remarks>
public static class ReadOnlyReplay
{
    public static ReadOnlyReplayDisposition Plan(long? afterSequence, long earliestResumableAfterSequence, long headSequence)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(headSequence);
        ArgumentOutOfRangeException.ThrowIfNegative(earliestResumableAfterSequence);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(earliestResumableAfterSequence, headSequence);

        if (afterSequence is not { } cursor) return ReadOnlyReplayDisposition.SnapshotRequired;
        if (cursor < 0) return ReadOnlyReplayDisposition.InvalidCursor;
        if (cursor < earliestResumableAfterSequence || cursor > headSequence)
            return ReadOnlyReplayDisposition.SnapshotRequired;
        return cursor == headSequence ? ReadOnlyReplayDisposition.CaughtUp : ReadOnlyReplayDisposition.Replay;
    }
}
