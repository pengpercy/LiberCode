namespace LiberCode.Core.Orchestration;

/// <summary>Measures the provider turn, without counting local preparation or finalization.</summary>
public sealed class ProviderTurnClock(TimeProvider? timeProvider = null)
{
    private readonly TimeProvider _time = timeProvider ?? TimeProvider.System;
    private long? _startedTimestamp;

    public DateTimeOffset? StartedAt { get; private set; }
    public long? DurationMilliseconds { get; private set; }

    public void Start()
    {
        if (_startedTimestamp is not null) return;
        StartedAt = _time.GetLocalNow();
        _startedTimestamp = _time.GetTimestamp();
    }

    public void Stop()
    {
        if (_startedTimestamp is not { } start || DurationMilliseconds is not null) return;
        DurationMilliseconds = Math.Max(0, (long)_time.GetElapsedTime(start).TotalMilliseconds);
    }
}
