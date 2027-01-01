using System.Data.Common;
using System.Diagnostics;
using Stopwatch = System.Diagnostics.Stopwatch;
using Avalonia.Threading;
using Microsoft.Data.Sqlite;

namespace LiberCode.ViewModels;

public sealed partial class MainWindowViewModel
{
    private DispatcherTimer? _threadSnoozeTimer;
    // The UI's effective wake and SQLite's durable expiry are independent.
    // A busy write must not retire the last opportunity to persist that wake.
    private long? _snoozePruneRetryStartedAt;
    private TimeSpan _snoozePruneRetryDelay;
    private int _snoozePruneBusyFailures;

    private bool SnoozeExpiryHostClosing => IsOrchestrationClosing || _hostLifetime.IsCancellationRequested;

    private void ClearSnoozePruneRetry()
    {
        _snoozePruneRetryStartedAt = null;
        _snoozePruneRetryDelay = TimeSpan.Zero;
        _snoozePruneBusyFailures = 0;
    }

    private void QueueSnoozePruneRetry()
    {
        if (SnoozeExpiryHostClosing)
        {
            ClearSnoozePruneRetry();
            return;
        }
        // One outstanding retry, with a bounded backoff. Monotonic elapsed time
        // prevents a wall-clock correction from postponing a transient retry.
        _snoozePruneRetryDelay = TimeSpan.FromSeconds(Math.Min(1 << _snoozePruneBusyFailures, 60));
        _snoozePruneBusyFailures = Math.Min(_snoozePruneBusyFailures + 1, 6);
        _snoozePruneRetryStartedAt = Stopwatch.GetTimestamp();
    }

    private TimeSpan? SnoozePruneRetryRemaining() => _snoozePruneRetryStartedAt is { } started
        ? _snoozePruneRetryDelay - Stopwatch.GetElapsedTime(started) : null;

    private void ScheduleThreadSnoozeExpiry()
    {
        _threadSnoozeTimer?.Stop();
        if (SnoozeExpiryHostClosing)
        {
            ClearSnoozePruneRetry();
            return;
        }
        var retry = SnoozePruneRetryRemaining();
        if (_snoozes.Count == 0 && retry is null) return;

        if (_threadSnoozeTimer is null)
        {
            _threadSnoozeTimer = new();
            _threadSnoozeTimer.Tick += (_, _) => ExpireThreadSnoozes();
        }
        // Periodically recheck long deadlines in case the machine clock changes.
        var milliseconds = _snoozes.Count == 0 ? double.PositiveInfinity :
            (_snoozes.Values.Min() - DateTimeOffset.UtcNow).TotalMilliseconds;
        if (retry is { } remaining) milliseconds = Math.Min(milliseconds, remaining.TotalMilliseconds);
        _threadSnoozeTimer.Interval = TimeSpan.FromMilliseconds(Math.Clamp(milliseconds, 1, 3_600_000));
        _threadSnoozeTimer.Start();
    }

    private void ExpireThreadSnoozes()
    {
        _threadSnoozeTimer?.Stop();
        if (SnoozeExpiryHostClosing)
        {
            ClearSnoozePruneRetry();
            return;
        }

        var now = DateTimeOffset.UtcNow;
        var due = _snoozes.Where(entry => entry.Value <= now).Select(entry => entry.Key).ToArray();
        if (due.Length > 0)
        {
            foreach (var id in due)
            {
                _snoozes.Remove(id);
                if (_threadUiStates.TryGetValue(id, out var state) && state.SnoozedUntil is { } deadline && deadline <= now)
                    _threadUiStates[id] = state with { SnoozedUntil = null };
            }
        }
        // Retry even after every expired row has left the visible snooze shelf.
        // The persistence method still owns the original raw deadline in its
        // transaction, so retries cannot replace the wake anchor or a peer's
        // new future deadline with this later observation time.
        if (due.Length > 0 || SnoozePruneRetryRemaining() is { } retry && retry <= TimeSpan.Zero)
            PrunePersistedThreadSnoozes(now);
        if (due.Length > 0) UpdateThreadRows();
        ScheduleThreadSnoozeExpiry();
    }

    private void PrunePersistedThreadSnoozes(DateTimeOffset now)
    {
        if (SnoozeExpiryHostClosing)
        {
            ClearSnoozePruneRetry();
            return;
        }
        try
        {
            PersistentEngine?.ExpireThreadSnoozes(now);
            ClearSnoozePruneRetry();
        }
        catch (SqliteException exception) when (exception.SqliteErrorCode is 5 or 6)
        {
            // SQLite BUSY / LOCKED: keep the existing awake presentation and
            // retry the exact durable expiry operation, not the UI mutation.
            QueueSnoozePruneRetry();
            Trace.TraceWarning("Could not clear expired thread snoozes: {0}", exception.ErrorCode);
        }
        catch (DbException exception)
        {
            // A malformed or otherwise permanent failure is not permission to
            // repeatedly attempt a write. Keep the existing awake presentation.
            ClearSnoozePruneRetry();
            Trace.TraceWarning("Could not clear expired thread snoozes: {0}", exception.ErrorCode);
        }
    }
}
