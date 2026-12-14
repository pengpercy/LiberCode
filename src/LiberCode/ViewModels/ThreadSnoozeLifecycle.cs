using System.Data.Common;
using System.Diagnostics;
using Avalonia.Threading;

namespace LiberCode.ViewModels;

public sealed partial class MainWindowViewModel
{
    private DispatcherTimer? _threadSnoozeTimer;

    private void ScheduleThreadSnoozeExpiry()
    {
        _threadSnoozeTimer?.Stop();
        if (_snoozes.Count == 0) return;

        if (_threadSnoozeTimer is null)
        {
            _threadSnoozeTimer = new();
            _threadSnoozeTimer.Tick += (_, _) => ExpireThreadSnoozes();
        }
        // Periodically recheck long deadlines in case the machine clock changes.
        var milliseconds = (_snoozes.Values.Min() - DateTimeOffset.UtcNow).TotalMilliseconds;
        _threadSnoozeTimer.Interval = TimeSpan.FromMilliseconds(Math.Clamp(milliseconds, 1, 3_600_000));
        _threadSnoozeTimer.Start();
    }

    private void ExpireThreadSnoozes()
    {
        _threadSnoozeTimer?.Stop();
        if (_hostLifetime.IsCancellationRequested) return;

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
            PrunePersistedThreadSnoozes(now);
            UpdateThreadRows();
        }
        ScheduleThreadSnoozeExpiry();
    }

    private void PrunePersistedThreadSnoozes(DateTimeOffset now)
    {
        try { PersistentEngine?.ExpireThreadSnoozes(now); }
        catch (DbException exception)
        {
            // An expired snooze still reads awake if the local store is busy.
            Trace.TraceWarning("Could not clear expired thread snoozes: {0}", exception.ErrorCode);
        }
    }
}
