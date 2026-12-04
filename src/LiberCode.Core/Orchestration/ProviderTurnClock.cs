namespace LiberCode.Core.Orchestration;

/// <summary>Measures the provider turn, without counting local preparation or finalization.</summary>
public sealed class ProviderTurnClock(TimeProvider? timeProvider = null)
{
    private readonly TimeProvider _time = timeProvider ?? TimeProvider.System;
    private long? _startedTimestamp;

    public DateTimeOffset? StartedAt { get; private set; }
    public long? DurationMilliseconds { get; private set; }
    public DateTimeOffset? ProviderCompletedAt { get; private set; }
    public DateTimeOffset? LocalSettlementStartedAt { get; private set; }
    public bool ProviderCompleted => ProviderCompletedAt is not null;

    public void Start()
    {
        if (_startedTimestamp is not null) return;
        StartedAt = _time.GetLocalNow();
        _startedTimestamp = _time.GetTimestamp();
    }

    public bool ObserveProviderEvent(bool confirmsCompletion, CancellationToken cancellationToken, bool ownsCurrentRun = true)
    {
        // A stale owner and traffic after the first terminal event cannot
        // change reply content, session identity, approvals or settlement.
        if (!ownsCurrentRun || ProviderCompleted) return false;
        // A terminal success handed to the still-owned consumer is authoritative.
        // Stop can race dispatch to its UI continuation after the event arrives.
        if (confirmsCompletion) MarkProviderCompleted();
        ThrowIfPendingCancellation(cancellationToken);
        return true;
    }

    public void ThrowIfPendingCancellation(CancellationToken cancellationToken)
    {
        if (!ProviderCompleted) cancellationToken.ThrowIfCancellationRequested();
    }

    public bool IsCancelledTeardownAfterSuccess(Exception error, CancellationToken cancellationToken) =>
        ProviderCompleted && cancellationToken.IsCancellationRequested && error is OperationCanceledException or IOException;

    public void MarkProviderCompleted()
    {
        Stop();
        ProviderCompletedAt ??= _time.GetUtcNow();
    }

    public void BeginLocalSettlement()
    {
        Stop();
        LocalSettlementStartedAt ??= _time.GetUtcNow();
    }

    public void Stop()
    {
        if (_startedTimestamp is not { } start || DurationMilliseconds is not null) return;
        DurationMilliseconds = Math.Max(0, (long)_time.GetElapsedTime(start).TotalMilliseconds);
    }
}
