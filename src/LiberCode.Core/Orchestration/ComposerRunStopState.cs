namespace LiberCode.Core.Orchestration;

/// <summary>
/// Records one Stop action for each exact locally owned run and guards the
/// primary button briefly after its seat changes from Stop to Send.
/// </summary>
public sealed class ComposerRunStopState(TimeProvider? timeProvider = null)
{
    public static TimeSpan SendClickGuard { get; } = TimeSpan.FromMilliseconds(500);

    private readonly TimeProvider _time = timeProvider ?? TimeProvider.System;
    private readonly Lock _gate = new();
    private readonly Dictionary<string, object> _pending = new(StringComparer.Ordinal);
    private readonly Dictionary<string, long> _landed = new(StringComparer.Ordinal);

    public bool TryRequest(string threadId, object capturedRun, object? activeRun, bool isFinalizing)
    {
        if (isFinalizing || !ReferenceEquals(capturedRun, activeRun)) return false;
        lock (_gate)
        {
            if (ReferenceEquals(_pending.GetValueOrDefault(threadId), capturedRun)) return false;
            PruneExpired();
            _landed.Remove(threadId);
            _pending[threadId] = capturedRun;
            return true;
        }
    }

    public bool IsStopping(string threadId, object? activeRun)
    {
        lock (_gate)
            return activeRun is not null && ReferenceEquals(_pending.GetValueOrDefault(threadId), activeRun);
    }

    public bool Complete(string threadId, object completedRun, object? currentRun = null)
    {
        lock (_gate)
        {
            // A late completion from an earlier run cannot clear or acknowledge
            // a newer stop. A normal completion with no Stop creates no guard.
            if (!ReferenceEquals(_pending.GetValueOrDefault(threadId), completedRun)) return false;
            PruneExpired();
            _pending.Remove(threadId);
            if (currentRun is not null && !ReferenceEquals(currentRun, completedRun)) return false;
            _landed[threadId] = _time.GetTimestamp();
            return true;
        }
    }

    public bool SuppressesSend(string threadId)
    {
        lock (_gate)
        {
            if (!_landed.TryGetValue(threadId, out var landedAt)) return false;
            if (_time.GetElapsedTime(landedAt) < SendClickGuard) return true;
            _landed.Remove(threadId);
            return false;
        }
    }

    private void PruneExpired()
    {
        if (_landed.Count == 0) return;
        foreach (var id in _landed.Where(item => _time.GetElapsedTime(item.Value) >= SendClickGuard)
                     .Select(item => item.Key).ToArray())
            _landed.Remove(id);
    }
}
