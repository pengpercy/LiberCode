namespace LiberCode.Core.Orchestration;

public enum TimelineFollowMode { FollowingEnd, AnchoringNewTurn, FreeScrolling }

public sealed record TimelineViewportPosition(string RowKey, string TurnId, double RowY, double ScrollOffset, bool AtEnd);

/// <summary>Decides which viewport may follow. It never moves a control.</summary>
public sealed class TimelineFollowPolicy
{
    public const double NewTurnInset = 24;
    private const int PositionLimit = 100;
    private readonly Dictionary<string, TimelineViewportPosition> _positions = new(StringComparer.Ordinal);
    private readonly LinkedList<string> _recent = new();
    private readonly Dictionary<string, LinkedListNode<string>> _recentNodes = new(StringComparer.Ordinal);
    private long _visit;
    private bool _leftEndAfterNavigation;

    public string? ThreadId { get; private set; }
    public long Visit => _visit;
    public TimelineFollowMode Mode { get; private set; } = TimelineFollowMode.FollowingEnd;
    public string? AnchorKey { get; private set; }

    public TimelineViewportPosition? Peek(string? threadId) =>
        threadId is null ? null : _positions.GetValueOrDefault(threadId);

    public TimelineViewportPosition? Open(string? threadId)
    {
        ThreadId = threadId;
        _visit++;
        var remembered = threadId is null ? null : _positions.GetValueOrDefault(threadId);
        SetMode(remembered is { AtEnd: false } ? TimelineFollowMode.FreeScrolling : TimelineFollowMode.FollowingEnd);
        return remembered;
    }

    public bool Owns(long visit, string? threadId) => _visit == visit &&
        string.Equals(ThreadId, threadId, StringComparison.Ordinal);

    public bool TryAnchor(string rowKey)
    {
        if (Mode != TimelineFollowMode.FollowingEnd || string.IsNullOrWhiteSpace(rowKey)) return false;
        Mode = TimelineFollowMode.AnchoringNewTurn;
        AnchorKey = rowKey;
        return true;
    }

    public void Navigate(bool atEnd = false)
    {
        if (Mode != TimelineFollowMode.FreeScrolling)
        {
            SetMode(TimelineFollowMode.FreeScrolling);
            _leftEndAfterNavigation = !atEnd;
        }
        else if (!atEnd)
            _leftEndAfterNavigation = true;
    }

    public void UserOffsetChanged(bool atEnd)
    {
        if (!atEnd)
            Navigate(atEnd: false);
        else if (Mode != TimelineFollowMode.FreeScrolling || _leftEndAfterNavigation)
            FollowEnd();
    }

    public void FollowEnd() => SetMode(TimelineFollowMode.FollowingEnd);

    public bool ReleaseAnchor(string rowKey, bool followEnd)
    {
        if (Mode != TimelineFollowMode.AnchoringNewTurn || !string.Equals(AnchorKey, rowKey, StringComparison.Ordinal))
            return false;
        SetMode(followEnd ? TimelineFollowMode.FollowingEnd : TimelineFollowMode.FreeScrolling);
        return true;
    }

    public void Remember(long visit, TimelineViewportPosition position)
    {
        if (_visit != visit || ThreadId is not { } key || !double.IsFinite(position.RowY) ||
            !double.IsFinite(position.ScrollOffset)) return;
        _positions[key] = position;
        if (_recentNodes.Remove(key, out var before)) _recent.Remove(before);
        _recentNodes[key] = _recent.AddLast(key);
        if (_recent.Count <= PositionLimit) return;
        var oldest = _recent.First!;
        _recent.RemoveFirst();
        _recentNodes.Remove(oldest.Value);
        _positions.Remove(oldest.Value);
    }

    public void Clear()
    {
        Open(null);
        _positions.Clear();
        _recent.Clear();
        _recentNodes.Clear();
    }

    private void SetMode(TimelineFollowMode mode)
    {
        Mode = mode;
        AnchorKey = null;
        // A restored away viewport (or one leaving an anchor) has already
        // left the end. Explicit navigation supplies its actual end state.
        _leftEndAfterNavigation = mode == TimelineFollowMode.FreeScrolling;
    }
}
