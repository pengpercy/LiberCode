using System.Data.Common;
using System.Diagnostics;
using Stopwatch = System.Diagnostics.Stopwatch;
using Avalonia.Threading;
using LiberCode.Core.Persistence;
using LiberCode.Helpers;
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

    // Preserve only exact, already-observed ordinary tracked owners while the
    // existing durable expiry/retry resolves. Each claim is bound to the local
    // cache instance created by that specific effective D1 expiry.
    private const int SnoozeExpiryProjectionLimit = 64;
    private sealed record SnoozeExpiryProjectionClaim(SidebarSnoozeWakeClaim Prior,
        ThreadUiState Awake, ProjectOption Project);
    private readonly Dictionary<string, SnoozeExpiryProjectionClaim> _snoozeExpiryProjectionClaims = new(StringComparer.Ordinal);

    private bool SnoozeExpiryHostClosing => IsOrchestrationClosing || _hostLifetime.IsCancellationRequested;

    private void ClearSnoozePruneRetry()
    {
        _snoozePruneRetryStartedAt = null;
        _snoozePruneRetryDelay = TimeSpan.Zero;
        _snoozePruneBusyFailures = 0;
        _snoozeExpiryProjectionClaims.Clear();
    }

    private void StopThreadSnoozeExpiry()
    {
        _threadSnoozeTimer?.Stop();
        ClearSnoozePruneRetry();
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
        var due = _snoozes.Where(entry => entry.Value <= now).ToArray();
        foreach (var (id, visibleDeadline) in due)
        {
            // A second local expiry supersedes any older pending presentation
            // claim for this same ID. Never let a retry restore an obsolete row.
            _snoozeExpiryProjectionClaims.Remove(id);
            _snoozes.Remove(id);
            if (_threadUiStates.TryGetValue(id, out var state) && state.SnoozedUntil is { } deadline && deadline <= now)
            {
                var awake = state with { SnoozedUntil = null };
                CaptureSnoozeExpiryProjection(id, visibleDeadline, state, awake);
                _threadUiStates[id] = awake;
            }
        }
        // Retry even after every expired row has left the visible snooze shelf.
        // The persistence method still owns the original raw deadline in its
        // transaction, so retries cannot replace the wake anchor or a peer's
        // new future deadline with this later observation time.
        var restored = (due.Length > 0 || SnoozePruneRetryRemaining() is { } retry && retry <= TimeSpan.Zero) &&
            PrunePersistedThreadSnoozes(now);
        if (due.Length > 0 || restored) UpdateThreadRows();
        ScheduleThreadSnoozeExpiry();
    }

    private void CaptureSnoozeExpiryProjection(string id, DateTimeOffset visibleDeadline, ThreadUiState prior, ThreadUiState awake)
    {
        if (PersistentEngine is null || IsStaticPreview || IsImportedPreview || IsScheduledWorker || SnoozeExpiryHostClosing ||
            _snoozeExpiryProjectionClaims.Count >= SnoozeExpiryProjectionLimit ||
            prior is not { IsPinned: false, IsSettled: false, IsArchived: false, AutoSettleEnabled: true,
                WorktreePath: null, SettledAt: null, SnoozedUntil: { } deadline } || !deadline.EqualsExact(visibleDeadline) ||
            _sidebarSnoozeWakeClaims.GetValueOrDefault(id) is not
                { State: { } observed, Observation: { Kind: AutoSettleSnoozeObservationKind.Tracked,
                    State: { } durablePrior, Witness: not null } } claim ||
            !ReferenceEquals(observed, prior) || durablePrior != prior ||
            durablePrior.SnoozedUntil is not { } exactPrior || !exactPrior.EqualsExact(deadline) ||
            !claim.Deadline.EqualsExact(deadline) ||
            claim.Thread.ThreadId != id || !OwnsSnoozeExpiryProjectionThread(claim) ||
            !CanOwnPassiveSettle(claim.Thread, out var project)) return;
        _snoozeExpiryProjectionClaims[id] = new(claim, awake, project);
    }

    private bool OwnsSnoozeExpiryProjectionThread(SidebarSnoozeWakeClaim claim) =>
        !SnoozeExpiryHostClosing && !IsStaticPreview && !IsImportedPreview && !IsScheduledWorker &&
        !claim.Thread.IsPinned && !claim.Thread.IsSettled && claim.Thread.ForkedFrom is null &&
        !claim.Thread.IsBorrowedWorktree && claim.Thread.DeviceLabel == Environment.MachineName &&
        Threads.Any(thread => ReferenceEquals(thread, claim.Thread)) &&
        Threads.Count(thread => thread.ThreadId == claim.Thread.ThreadId) == 1;

    private bool OwnsSnoozeExpiryProjection(SnoozeExpiryProjectionClaim claim) =>
        OwnsSnoozeExpiryProjectionThread(claim.Prior) &&
        ReferenceEquals(_threadUiStates.GetValueOrDefault(claim.Prior.Thread.ThreadId), claim.Awake) &&
        !_snoozes.ContainsKey(claim.Prior.Thread.ThreadId) &&
        CanOwnPassiveSettle(claim.Prior.Thread, out var currentProject) && ReferenceEquals(currentProject, claim.Project);

    private bool RestorePeerFutureSnoozeProjections(SqliteOrchestrationEngine store)
    {
        if (_snoozeExpiryProjectionClaims.Count == 0) return false;
        var changed = false;
        var reads = 0;
        var began = Stopwatch.GetTimestamp();
        foreach (var claim in _snoozeExpiryProjectionClaims.Values.ToArray())
        {
            if (SnoozeExpiryHostClosing || reads >= SnoozeExpiryProjectionLimit ||
                Stopwatch.GetElapsedTime(began) >= TimeSpan.FromMilliseconds(150)) break;
            if (!OwnsSnoozeExpiryProjection(claim) || claim.Prior.State is not { } prior) continue;
            try
            {
                reads++;
                // Disagreement alone is not authority. The store exposes a
                // refreshable state only for the exact same owner and a
                // deadline-only change; never copy unrelated peer metadata.
                var observed = store.ReadAutoSettleSnoozeObservation(claim.Prior.Thread, prior);
                if (observed is not { Kind: AutoSettleSnoozeObservationKind.Denied, State: { } fresh } ||
                    fresh.SnoozedUntil is not { } future || future <= DateTimeOffset.UtcNow ||
                    future.EqualsExact(claim.Prior.Deadline) || (fresh with { SnoozedUntil = prior.SnoozedUntil }) != prior ||
                    !OwnsSnoozeExpiryProjection(claim)) continue;
                if (reads >= SnoozeExpiryProjectionLimit || Stopwatch.GetElapsedTime(began) >= TimeSpan.FromMilliseconds(150)) break;
                reads++;
                // Require the newer deadline's actual tracked receipt as well;
                // the second bounded read rechecks project and policy/epoch.
                // It must remain in D1's exact authorization and use a new
                // generation/deadline; never bridge a policy revision. If the
                // peer changes it again, do not chase newer versions.
                var verified = store.ReadAutoSettleSnoozeObservation(claim.Prior.Thread, fresh);
                if (verified is not { Kind: AutoSettleSnoozeObservationKind.Tracked, State: { } current, Witness: { } replacement } ||
                    current != fresh || current.SnoozedUntil is not { } exact || !exact.EqualsExact(future) ||
                    !replacement.IsReplacementInSameAuthorization(claim.Prior.Observation?.Witness) ||
                    exact <= DateTimeOffset.UtcNow || !OwnsSnoozeExpiryProjection(claim)) continue;
                var id = claim.Prior.Thread.ThreadId;
                _threadUiStates[id] = current;
                _snoozes[id] = exact;
                _sidebarSnoozeWakeClaims[id] = new(claim.Prior.Thread, current, exact, verified);
                changed = true;
            }
            catch (Exception error) when (error is DbException or IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
            {
                // This is a read-only presentation refresh, not the durable
                // pruning operation. An unavailable peer read is never a new
                // retry/poll or permission to mutate anything.
                AppDiagnostics.Event("sidebar.snooze_expiry_projection_failed", error);
                break;
            }
        }
        return changed;
    }

    private bool PrunePersistedThreadSnoozes(DateTimeOffset now)
    {
        if (SnoozeExpiryHostClosing)
        {
            ClearSnoozePruneRetry();
            return false;
        }
        try
        {
            var store = PersistentEngine;
            store?.ExpireThreadSnoozes(now);
            var restored = store is not null && RestorePeerFutureSnoozeProjections(store);
            ClearSnoozePruneRetry();
            return restored;
        }
        catch (SqliteException exception) when (exception.SqliteErrorCode is 5 or 6)
        {
            // SQLite BUSY / LOCKED: keep the existing awake presentation and
            // retry the exact durable expiry operation, not the UI mutation.
            QueueSnoozePruneRetry();
            Trace.TraceWarning("Could not clear expired thread snoozes: {0}", exception.ErrorCode);
            return false;
        }
        catch (DbException exception)
        {
            // A malformed or otherwise permanent failure is not permission to
            // repeatedly attempt a write. Keep the existing awake presentation.
            ClearSnoozePruneRetry();
            Trace.TraceWarning("Could not clear expired thread snoozes: {0}", exception.ErrorCode);
            return false;
        }
    }
}
