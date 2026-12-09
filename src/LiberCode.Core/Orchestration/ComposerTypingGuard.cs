using System.Collections.Immutable;

namespace LiberCode.Core.Orchestration;

/// <summary>Defers only presentation of newly arrived requests while the current draft is being edited.</summary>
/// <remarks>Callers retain all approval ownership and authorization checks. The clock is monotonic milliseconds.</remarks>
public sealed class ComposerTypingGuard
{
    public const int IdleMilliseconds = 1500;
    private readonly HashSet<string> _seen = new(StringComparer.Ordinal);
    private ImmutableHashSet<string> _held = ImmutableHashSet.Create<string>(StringComparer.Ordinal);
    private bool _focused;
    private long? _lastTypedAt;

    public IReadOnlySet<string> Held => _held;

    public void ResetScope()
    {
        _seen.Clear();
        Release();
        // The same editor may remain focused while its draft target changes.
    }

    public void Focus() => _focused = true;

    public void Blur()
    {
        _focused = false;
        Release();
    }

    public void Type(long now) => _lastTypedAt = now;
    public void Send() => Release();
    public void Idle() => Release();

    public int RemainingMilliseconds(long now) =>
        _lastTypedAt is { } last && now >= last && now - last < IdleMilliseconds
            ? (int)(IdleMilliseconds - (now - last))
            : 0;

    public void TrackRequests(IReadOnlyCollection<string> requests, long now)
    {
        var next = _held.Intersect(requests);
        var typing = _focused && RemainingMilliseconds(now) > 0;
        foreach (var id in requests)
            if (_seen.Add(id) && typing)
                next = next.Add(id);
        if (!_held.SetEquals(next))
            _held = next;
    }

    private void Release()
    {
        if (!_held.IsEmpty) _held = _held.Clear();
        _lastTypedAt = null;
    }
}
