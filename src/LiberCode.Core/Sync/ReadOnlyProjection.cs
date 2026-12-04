using System.Collections.Immutable;

namespace LiberCode.Core.Sync;

public sealed record ReadOnlyProjectionRow(string Key, string Text);

/// <summary>A change notification for a display row, not a command or an external action.</summary>
public sealed record ReadOnlyProjectionIncrement(string Stream, long Sequence, string Key, string? Text);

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
