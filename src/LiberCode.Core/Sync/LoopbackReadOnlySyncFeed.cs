using LiberCode.Contracts;

namespace LiberCode.Core.Sync;

/// <summary>Explicit display data for one approved thread. Never queries the workspace.</summary>
public sealed class LoopbackReadOnlySyncFeed
{
    public const int Version = 1;
    public const int ReplayCapacity = 64;
    private readonly object _gate = new();
    private readonly Queue<ReadOnlyProjectionIncrement> _recent = new();
    private ReadOnlyProjection _projection;
    internal GuestThreadScope Scope { get; }

    public LoopbackReadOnlySyncFeed(GuestThreadScope scope, IEnumerable<ReadOnlyProjectionRow> approvedRows)
    {
        ArgumentNullException.ThrowIfNull(scope);
        if (!ValidId(scope.EnvironmentId) || !ValidId(scope.ProjectId) || !ValidId(scope.ThreadId))
            throw new ArgumentException("An exact scope is required.", nameof(scope));
        Scope = scope;
        _projection = ReadOnlyProjection.FromSnapshot(Guid.NewGuid().ToString("N"), 0, approvedRows, SelectVersion());
    }

    public ProjectionIncrementDisposition Publish(GuestThreadScope scope, string rowKey, string? displayText)
    {
        if (scope != Scope) return ProjectionIncrementDisposition.WrongStream;
        lock (_gate)
        {
            if (_projection.Sequence == long.MaxValue) return ProjectionIncrementDisposition.LimitExceeded;
            var increment = new ReadOnlyProjectionIncrement(_projection.Stream, _projection.Sequence + 1, rowKey, displayText, Version);
            var result = _projection.Apply(increment);
            if (result.Disposition != ProjectionIncrementDisposition.Applied) return result.Disposition;
            _projection = result.Projection;
            _recent.Enqueue(increment);
            if (_recent.Count > ReplayCapacity) _recent.Dequeue();
            return result.Disposition;
        }
    }

    internal LoopbackSyncReply Read(string? epoch, long? sequence)
    {
        lock (_gate)
        {
            if (epoch == _projection.Stream && sequence is >= 0 && sequence <= _projection.Sequence &&
                _projection.Sequence - sequence.Value <= _recent.Count)
            {
                var replay = _recent.Where(increment => increment.Sequence > sequence.Value).ToArray();
                if (replay.Sum(increment => increment.Key.Length + (increment.Text?.Length ?? 0)) <= ReadOnlyProjection.MaximumSnapshotCharacters)
                    return new("replay", Version, _projection.Stream, _projection.Sequence, null, replay);
            }

            return new("snapshot", Version, _projection.Stream, _projection.Sequence,
                _projection.CaptureCheckpoint().Rows.ToArray(), null);
        }
    }

    internal static ReadOnlySyncVersionResult SelectVersion() => ReadOnlySyncVersionNegotiation.Negotiate([Version], [Version]);
    internal static bool ValidId(string? id) => id is { Length: > 0 and <= 160 } && char.IsAsciiLetterOrDigit(id[0]) &&
        id.All(ch => char.IsAsciiLetterOrDigit(ch) || ch is '-' or '_' or '.' or ':');
}
