namespace LiberCode.Core.Orchestration;

/// <summary>Measures visible activity from local turn acceptance, independently of provider execution timing.</summary>
public sealed class TurnActivityClock
{
    private const long Running = -1;
    private readonly TimeProvider _time;
    private readonly long _startedAt;
    private long _stoppedElapsed = Running;

    public TurnActivityClock(TimeProvider? timeProvider = null)
    {
        _time = timeProvider ?? TimeProvider.System;
        _startedAt = _time.GetTimestamp();
    }

    /// <summary>Reads the live or frozen elapsed time without publishing or persisting anything.</summary>
    public long ElapsedMilliseconds
    {
        get
        {
            var stopped = Volatile.Read(ref _stoppedElapsed);
            if (stopped != Running) return stopped;
            var elapsed = MeasureMilliseconds();
            stopped = Volatile.Read(ref _stoppedElapsed);
            return stopped == Running ? elapsed : stopped;
        }
    }

    /// <summary>Freezes the visible elapsed time at the first terminal transition.</summary>
    public void Stop()
    {
        if (Volatile.Read(ref _stoppedElapsed) == Running)
            Interlocked.CompareExchange(ref _stoppedElapsed, MeasureMilliseconds(), Running);
    }

    private long MeasureMilliseconds() =>
        Math.Max(0, _time.GetElapsedTime(_startedAt).Ticks / TimeSpan.TicksPerMillisecond);
}
