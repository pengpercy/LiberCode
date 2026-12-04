using System.Collections.Immutable;

namespace LiberCode.Core.Sync;

public sealed record ReadOnlyProjectionRow(string Key, string Text);

/// <summary>A change notification for a display row, not a command or an external action.</summary>
public sealed record ReadOnlyProjectionIncrement(string Stream, long Sequence, string Key, string? Text);

/// <summary>Local display state and at most one verified replay increment; not an authorization token.</summary>
public sealed record ReadOnlyProjectionCheckpoint(string Stream, long Sequence, ImmutableArray<ReadOnlyProjectionRow> Rows,
    ReadOnlyProjectionIncrement? LatestReplay);

public enum ProjectionIncrementDisposition
{
    Applied,
    Duplicate,
    Stale,
    Conflict,
    Gap,
    WrongStream,
    InvalidIncrement
}

public sealed record ProjectionIncrementResult(ProjectionIncrementDisposition Disposition, ReadOnlyProjection Projection);

/// <summary>An immutable display snapshot and a dense replay cursor for one already selected stream.</summary>
/// <remarks>
/// Use only when the producer supplies a contiguous sequence in this projection's own sequence
/// space. A filtered feed with sparse source event IDs must not use those IDs here. The stream
/// identifier must change with its sequence epoch. This type does not provide authorization.
/// </remarks>
public sealed class ReadOnlyProjection
{
    private readonly ReadOnlyProjectionIncrement? _lastApplied;

    public string Stream { get; }
    public long Sequence { get; }
    public ImmutableDictionary<string, string> Rows { get; }

    private ReadOnlyProjection(string stream, long sequence, ImmutableDictionary<string, string> rows,
        ReadOnlyProjectionIncrement? lastApplied)
    {
        Stream = stream;
        Sequence = sequence;
        Rows = rows;
        _lastApplied = lastApplied;
    }

    public static ReadOnlyProjection FromSnapshot(string stream, long sequence, IEnumerable<ReadOnlyProjectionRow> rows)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(stream);
        ArgumentOutOfRangeException.ThrowIfNegative(sequence);
        ArgumentNullException.ThrowIfNull(rows);
        var snapshot = ImmutableDictionary.CreateBuilder<string, string>(StringComparer.Ordinal);
        foreach (var row in rows)
        {
            if (row is null || string.IsNullOrWhiteSpace(row.Key) || row.Text is null || snapshot.ContainsKey(row.Key))
                throw new ArgumentException("Each snapshot row must have a unique non-empty key and display text.", nameof(rows));
            snapshot.Add(row.Key, row.Text);
        }
        return new(stream, sequence, snapshot.ToImmutable(), lastApplied: null);
    }

    /// <summary>
    /// Captures a single immutable local checkpoint. No previous events,
    /// remote intents, or pending effects are kept.
    /// </summary>
    public ReadOnlyProjectionCheckpoint CaptureCheckpoint() => new(Stream, Sequence,
        [.. Rows.OrderBy(row => row.Key, StringComparer.Ordinal).Select(row => new ReadOnlyProjectionRow(row.Key, row.Value))],
        _lastApplied);

    /// <summary>
    /// Reopens a trusted local checkpoint in the expected stream epoch.
    /// Validation checks consistency; it does not establish checkpoint authenticity.
    /// </summary>
    public static ReadOnlyProjection RestoreCheckpoint(string expectedStream, ReadOnlyProjectionCheckpoint checkpoint)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(expectedStream);
        ArgumentNullException.ThrowIfNull(checkpoint);
        if (!string.Equals(expectedStream, checkpoint.Stream, StringComparison.Ordinal) || checkpoint.Rows.IsDefault)
            throw new ArgumentException("The checkpoint is incomplete or belongs to another stream.", nameof(checkpoint));

        var snapshot = FromSnapshot(checkpoint.Stream, checkpoint.Sequence, checkpoint.Rows);
        if (checkpoint.LatestReplay is not { } replay) return snapshot;

        // A checkpoint is display state plus a replay identity, not a replay
        // request. Never reapply the last increment to force the rows to match.
        if (!string.Equals(replay.Stream, snapshot.Stream, StringComparison.Ordinal) ||
            replay.Sequence <= 0 || replay.Sequence != snapshot.Sequence || string.IsNullOrWhiteSpace(replay.Key) ||
            !string.Equals(snapshot.Rows.GetValueOrDefault(replay.Key), replay.Text, StringComparison.Ordinal))
            throw new ArgumentException("The checkpoint's replay receipt does not match its display state.", nameof(checkpoint));

        return new(snapshot.Stream, snapshot.Sequence, snapshot.Rows, replay);
    }

    /// <summary>
    /// Applies only the next increment. A null Text removes that display row.
    /// Invalid input and replay observations return this exact snapshot unchanged.
    /// </summary>
    public ProjectionIncrementResult Apply(ReadOnlyProjectionIncrement increment)
    {
        ArgumentNullException.ThrowIfNull(increment);
        ProjectionIncrementResult Reject(ProjectionIncrementDisposition disposition) => new(disposition, this);
        if (!string.Equals(Stream, increment.Stream, StringComparison.Ordinal))
            return Reject(ProjectionIncrementDisposition.WrongStream);
        if (increment.Sequence <= 0 || string.IsNullOrWhiteSpace(increment.Key))
            return Reject(ProjectionIncrementDisposition.InvalidIncrement);
        // Only the latest applied increment is kept, so older deliveries and
        // those already covered by the snapshot cannot be verified as duplicates.
        if (increment.Sequence < Sequence || (increment.Sequence == Sequence && _lastApplied is null))
            return Reject(ProjectionIncrementDisposition.Stale);
        if (increment.Sequence == Sequence)
            return Reject(increment == _lastApplied ? ProjectionIncrementDisposition.Duplicate : ProjectionIncrementDisposition.Conflict);
        if (increment.Sequence - Sequence != 1)
            return Reject(ProjectionIncrementDisposition.Gap);

        var rows = increment.Text is null ? Rows.Remove(increment.Key) : Rows.SetItem(increment.Key, increment.Text);
        return new(ProjectionIncrementDisposition.Applied, new(Stream, increment.Sequence, rows, increment));
    }
}
