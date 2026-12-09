using System.Collections.Immutable;
using LiberCode.Contracts;

namespace LiberCode.Core.Sync;

public sealed record ReadOnlyProjectionRow(string Key, string Text);

/// <summary>A change notification for a display row, not a command or an external action.</summary>
public sealed record ReadOnlyProjectionIncrement(string Stream, long Sequence, string Key, string? Text, int? ProtocolVersion = null);

/// <summary>Local display state and at most one verified replay increment; not an authorization token.</summary>
public sealed record ReadOnlyProjectionCheckpoint(string Stream, long Sequence, ImmutableArray<ReadOnlyProjectionRow> Rows,
    ReadOnlyProjectionIncrement? LatestReplay, int? ProtocolVersion = null);

public enum ProjectionIncrementDisposition
{
    Applied,
    Duplicate,
    Stale,
    Conflict,
    Gap,
    WrongStream,
    InvalidIncrement,
    WrongProtocolVersion,
    LimitExceeded
}

public sealed record ProjectionIncrementResult(ProjectionIncrementDisposition Disposition, ReadOnlyProjection Projection);

public enum ProjectionReplayDisposition { Complete, SnapshotRequired, InvalidBatch, LimitExceeded }

/// <summary>Offline replay result. A failed batch never returns a partially replayed projection.</summary>
/// <remarks>FailedIndex is the zero-based position of the first rejected increment, when applicable.</remarks>
public sealed record ProjectionReplayResult(ProjectionReplayDisposition Disposition, ReadOnlyProjection? Projection,
    int? FailedIndex = null, ProjectionIncrementDisposition? IncrementDisposition = null);

public enum ProjectionSnapshotDisposition { Replaced, InvalidSnapshot, LimitExceeded }
public sealed record ProjectionSnapshotResult(ProjectionSnapshotDisposition Disposition, ReadOnlyProjection Projection);

/// <summary>An immutable display snapshot and a dense replay cursor for one already selected stream.</summary>
/// <remarks>
/// Use only when the producer supplies a contiguous sequence in this projection's own sequence
/// space. A filtered feed with sparse source event IDs must not use those IDs here. The stream
/// identifier must change with its sequence epoch. This type does not provide authorization.
/// </remarks>
public sealed class ReadOnlyProjection
{
    public const int MaximumReplayBatch = 1_024;
    public const int MaximumRows = 4_096;
    public const int MaximumIdentifierCharacters = 256;
    public const int MaximumRowTextCharacters = 64 * 1_024;
    public const int MaximumSnapshotCharacters = 2 * 1_024 * 1_024;

    private readonly ReadOnlyProjectionIncrement? _lastApplied;
    private readonly int _snapshotCharacters;

    private sealed class SnapshotLimitException(string parameter)
        : ArgumentException("The offline projection exceeds its resource limits.", parameter);

    public string Stream { get; }
    public long Sequence { get; }
    public int? ProtocolVersion { get; }
    public ImmutableDictionary<string, string> Rows { get; }

    private ReadOnlyProjection(string stream, long sequence, ImmutableDictionary<string, string> rows,
        ReadOnlyProjectionIncrement? lastApplied, int? protocolVersion, int snapshotCharacters)
    {
        _snapshotCharacters = snapshotCharacters;
        Stream = stream;
        Sequence = sequence;
        ProtocolVersion = protocolVersion;
        Rows = rows;
        _lastApplied = lastApplied;
    }

    public static ReadOnlyProjection FromSnapshot(string stream, long sequence, IEnumerable<ReadOnlyProjectionRow> rows) =>
        FromSnapshotCore(stream, sequence, rows, null);

    public static ReadOnlyProjection FromSnapshot(string stream, long sequence, IEnumerable<ReadOnlyProjectionRow> rows,
        ReadOnlySyncVersionResult protocol) => FromSnapshotCore(stream, sequence, rows, RequireSelectedVersion(protocol));

    private static ReadOnlyProjection FromSnapshotCore(string stream, long sequence, IEnumerable<ReadOnlyProjectionRow> rows,
        int? protocolVersion)
    {
        if (stream is { Length: > MaximumIdentifierCharacters }) throw new SnapshotLimitException(nameof(stream));
        ArgumentException.ThrowIfNullOrWhiteSpace(stream);
        if (!IsWellFormedUtf16(stream)) throw new ArgumentException("The stream must be valid Unicode.", nameof(stream));
        ArgumentOutOfRangeException.ThrowIfNegative(sequence);
        ArgumentNullException.ThrowIfNull(rows);
        if (rows.TryGetNonEnumeratedCount(out var count) && count > MaximumRows)
            throw new SnapshotLimitException(nameof(rows));

        var snapshot = ImmutableDictionary.CreateBuilder<string, string>(StringComparer.Ordinal);
        var characters = 0;
        foreach (var row in rows)
        {
            if (snapshot.Count == MaximumRows || row?.Key is { Length: > MaximumIdentifierCharacters } ||
                row?.Text is { Length: > MaximumRowTextCharacters })
                throw new SnapshotLimitException(nameof(rows));
            if (row is null || string.IsNullOrWhiteSpace(row.Key) || row.Text is null || snapshot.ContainsKey(row.Key) ||
                !IsWellFormedUtf16(row.Key) || !IsWellFormedUtf16(row.Text))
                throw new ArgumentException("Each snapshot row must have a unique non-empty key and valid Unicode display text.", nameof(rows));
            characters += row.Key.Length + row.Text.Length;
            if (characters > MaximumSnapshotCharacters) throw new SnapshotLimitException(nameof(rows));
            snapshot.Add(row.Key, row.Text);
        }
        return new(stream, sequence, snapshot.ToImmutable(), null, protocolVersion, characters);
    }

    /// <summary>
    /// Validates a replacement in the same stream epoch and protocol. Failure
    /// retains this exact verified projection, including its watermark and receipt.
    /// Limits count UTF-16 code units in the already decoded display model, not wire bytes.
    /// </summary>
    public ProjectionSnapshotResult ReplaceSnapshot(string stream, long sequence, IEnumerable<ReadOnlyProjectionRow> rows,
        int? protocolVersion = null)
    {
        if (!string.Equals(Stream, stream, StringComparison.Ordinal) || ProtocolVersion != protocolVersion || sequence < Sequence)
            return new(ProjectionSnapshotDisposition.InvalidSnapshot, this);
        try
        {
            var candidate = FromSnapshotCore(Stream, sequence, rows, ProtocolVersion);
            if (sequence != Sequence) return new(ProjectionSnapshotDisposition.Replaced, candidate);
            // A snapshot at the same watermark must prove exactly the same
            // rows. Keep the receipt, which the replacement wire does not carry.
            var sameRows = candidate.Rows.Count == Rows.Count && candidate._snapshotCharacters == _snapshotCharacters &&
                candidate.Rows.All(row => Rows.TryGetValue(row.Key, out var existing) &&
                    string.Equals(existing, row.Value, StringComparison.Ordinal));
            return new(sameRows ? ProjectionSnapshotDisposition.Replaced : ProjectionSnapshotDisposition.InvalidSnapshot, this);
        }
        catch (SnapshotLimitException) { return new(ProjectionSnapshotDisposition.LimitExceeded, this); }
        catch (ArgumentException) { return new(ProjectionSnapshotDisposition.InvalidSnapshot, this); }
    }

    /// <summary>
    /// Captures a single immutable local checkpoint. No previous events,
    /// remote intents, or pending effects are kept.
    /// </summary>
    public ReadOnlyProjectionCheckpoint CaptureCheckpoint() => new(Stream, Sequence,
        [.. Rows.OrderBy(row => row.Key, StringComparer.Ordinal).Select(row => new ReadOnlyProjectionRow(row.Key, row.Value))],
        _lastApplied, ProtocolVersion);

    /// <summary>
    /// Reopens a trusted local checkpoint in the expected stream epoch.
    /// Validation checks consistency; it does not establish checkpoint authenticity.
    /// </summary>
    public static ReadOnlyProjection RestoreCheckpoint(string expectedStream, ReadOnlyProjectionCheckpoint checkpoint) =>
        RestoreCheckpointCore(expectedStream, checkpoint, null);

    public static ReadOnlyProjection RestoreCheckpoint(string expectedStream, ReadOnlyProjectionCheckpoint checkpoint,
        ReadOnlySyncVersionResult protocol) => RestoreCheckpointCore(expectedStream, checkpoint, RequireSelectedVersion(protocol));

    private static ReadOnlyProjection RestoreCheckpointCore(string expectedStream, ReadOnlyProjectionCheckpoint checkpoint,
        int? expectedVersion)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(expectedStream);
        ArgumentNullException.ThrowIfNull(checkpoint);
        if (!string.Equals(expectedStream, checkpoint.Stream, StringComparison.Ordinal) || checkpoint.Rows.IsDefault)
            throw new ArgumentException("The checkpoint is incomplete or belongs to another stream.", nameof(checkpoint));

        if (checkpoint.ProtocolVersion != expectedVersion)
            throw new ArgumentException("The checkpoint does not match the expected protocol version.", nameof(checkpoint));

        var snapshot = FromSnapshotCore(checkpoint.Stream, checkpoint.Sequence, checkpoint.Rows, expectedVersion);
        if (checkpoint.LatestReplay is not { } replay) return snapshot;

        // A checkpoint is display state plus a replay identity, not a replay
        // request. Never reapply the last increment to force the rows to match.
        if (!string.Equals(replay.Stream, snapshot.Stream, StringComparison.Ordinal) ||
            replay.ProtocolVersion != expectedVersion || replay.Sequence <= 0 || replay.Sequence != snapshot.Sequence ||
            replay.Key is { Length: > MaximumIdentifierCharacters } || string.IsNullOrWhiteSpace(replay.Key) ||
            !IsWellFormedUtf16(replay.Key) || !string.Equals(snapshot.Rows.GetValueOrDefault(replay.Key), replay.Text, StringComparison.Ordinal))
            throw new ArgumentException("The checkpoint's replay receipt does not match its display state.", nameof(checkpoint));

        return new(snapshot.Stream, snapshot.Sequence, snapshot.Rows, replay, expectedVersion, snapshot._snapshotCharacters);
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
        if (ProtocolVersion != increment.ProtocolVersion)
            return Reject(ProjectionIncrementDisposition.WrongProtocolVersion);
        if (increment.Key is { Length: > MaximumIdentifierCharacters } || increment.Text is { Length: > MaximumRowTextCharacters })
            return Reject(ProjectionIncrementDisposition.LimitExceeded);
        if (increment.Sequence <= 0 || string.IsNullOrWhiteSpace(increment.Key) || !IsWellFormedUtf16(increment.Key) ||
            increment.Text is { } candidateText && !IsWellFormedUtf16(candidateText))
            return Reject(ProjectionIncrementDisposition.InvalidIncrement);
        // Only the latest applied increment is kept, so older deliveries and
        // those already covered by the snapshot cannot be verified as duplicates.
        if (increment.Sequence < Sequence || (increment.Sequence == Sequence && _lastApplied is null))
            return Reject(ProjectionIncrementDisposition.Stale);
        if (increment.Sequence == Sequence)
            return Reject(increment == _lastApplied ? ProjectionIncrementDisposition.Duplicate : ProjectionIncrementDisposition.Conflict);
        if (increment.Sequence - Sequence != 1)
            return Reject(ProjectionIncrementDisposition.Gap);

        var hasRow = Rows.TryGetValue(increment.Key, out var oldText);
        var characters = _snapshotCharacters - (hasRow ? increment.Key.Length + oldText!.Length : 0);
        if (increment.Text is { } text)
        {
            characters += increment.Key.Length + text.Length;
            if ((!hasRow && Rows.Count >= MaximumRows) || characters > MaximumSnapshotCharacters)
                return Reject(ProjectionIncrementDisposition.LimitExceeded);
        }
        var rows = increment.Text is null ? Rows.Remove(increment.Key) : Rows.SetItem(increment.Key, increment.Text);
        return new(ProjectionIncrementDisposition.Applied, new(Stream, increment.Sequence, rows, increment, ProtocolVersion, characters));
    }

    /// <summary>
    /// Reduces one ordered offline batch atomically. A sequence gap requires a
    /// fresh snapshot; neither the gap nor an accepted prefix advances the caller's checkpoint.
    /// </summary>
    public ProjectionReplayResult ReplayBatch(IReadOnlyList<ReadOnlyProjectionIncrement> increments)
    {
        ArgumentNullException.ThrowIfNull(increments);
        if (increments.Count > MaximumReplayBatch) return new(ProjectionReplayDisposition.LimitExceeded, null);

        var candidate = this;
        for (var i = 0; i < increments.Count; i++)
        {
            // Do not infer duplicates from stale deliveries; only the existing
            // single-step receipt can recognize an exact repeat.
            if (increments[i] is not { } increment)
                return new(ProjectionReplayDisposition.InvalidBatch, null, i, ProjectionIncrementDisposition.InvalidIncrement);
            var result = candidate.Apply(increment);
            switch (result.Disposition)
            {
                case ProjectionIncrementDisposition.Applied:
                case ProjectionIncrementDisposition.Duplicate:
                    candidate = result.Projection;
                    break;
                case ProjectionIncrementDisposition.Gap:
                    return new(ProjectionReplayDisposition.SnapshotRequired, null, i, result.Disposition);
                case ProjectionIncrementDisposition.LimitExceeded:
                    return new(ProjectionReplayDisposition.LimitExceeded, null, i, result.Disposition);
                default:
                    return new(ProjectionReplayDisposition.InvalidBatch, null, i, result.Disposition);
            }
        }
        return new(ProjectionReplayDisposition.Complete, candidate);
    }

    private static bool IsWellFormedUtf16(string value)
    {
        // JSON serializers can replace lone surrogate units with U+FFFD. Fail
        // closed before accepting any state that cannot round-trip losslessly.
        for (var index = 0; index < value.Length; index++)
        {
            if (!char.IsSurrogate(value[index])) continue;
            if (!char.IsSurrogatePair(value, index)) return false;
            index++;
        }
        return true;
    }

    private static int RequireSelectedVersion(ReadOnlySyncVersionResult protocol) =>
        protocol.Disposition == ReadOnlySyncVersionDisposition.Selected && protocol.Version is { } version && version > 0
            ? version : throw new ArgumentException("An explicitly selected protocol version is required.", nameof(protocol));
}
