namespace LiberCode.Core.Orchestration;

/// <summary>In-memory clock/event hint only; SQLite still decides whether delivery is authorized.</summary>
public sealed class UsageLimitRecoveryWakeGate
{
    private long _revision = 1;
    private long _sweptRevision;
    private DateTimeOffset? _wakeAt;

    public void Invalidate() => _revision++;

    public bool TryBegin(DateTimeOffset now, out long revision, out bool invalidated)
    {
        revision = _revision;
        invalidated = revision != _sweptRevision;
        return invalidated || _wakeAt <= now;
    }

    public void Record(long revision, DateTimeOffset? wakeAt)
    {
        _sweptRevision = revision;
        _wakeAt = wakeAt;
    }
}
