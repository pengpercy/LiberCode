using System.Data.Common;
using System.Diagnostics;
using Avalonia.Threading;
using LiberCode.Contracts;
using LiberCode.Core.Automation;
using LiberCode.Core.Persistence;
using LiberCode.Helpers;

namespace LiberCode.ViewModels;

public sealed partial class MainWindowViewModel
{
    private DispatcherTimer? _autoSettleTimer;
    private bool _autoSettleHostOpen;
    private bool _autoSettleSweepRunning;
    private string? _autoSettleCursor;
    private const int AutoSettleSweepLimit = 32;

    // The ordinary desktop window owns this timer; imported/static previews and
    // scheduled workers never enroll or run an inactivity sweep.
    internal void StartLocalAutoSettle()
    {
        if (_autoSettleHostOpen || IsStaticPreview || IsImportedPreview || IsScheduledWorker ||
            IsOrchestrationClosing || PersistentEngine is null) return;
        _autoSettleHostOpen = true;
        Settings.AutoSettlePolicyChanged += RefreshLocalAutoSettle;
        RefreshLocalAutoSettle();
    }

    internal void StopLocalAutoSettle()
    {
        if (!_autoSettleHostOpen) return;
        _autoSettleHostOpen = false;
        Settings.AutoSettlePolicyChanged -= RefreshLocalAutoSettle;
        RetireAutoSettleTimer();
    }

    private void RetireAutoSettleTimer()
    {
        if (_autoSettleTimer is { } timer)
        {
            timer.Stop();
            timer.Tick -= OnAutoSettleTick;
            _autoSettleTimer = null;
        }
        _autoSettleCursor = null;
    }

    private void RefreshLocalAutoSettle()
    {
        if (!_autoSettleHostOpen || IsOrchestrationClosing || PersistentEngine is not { } store) return;
        try
        {
            if (!AutoSettlePolicy.TryRead(store.ReadSetting(AutoSettlePolicy.SettingKey), out var policy) ||
                !policy.Enabled)
            {
                RetireAutoSettleTimer();
                return;
            }
            _autoSettleCursor = null;
            if (_autoSettleTimer is not null) return;
            _autoSettleTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMinutes(1) };
            _autoSettleTimer.Tick += OnAutoSettleTick;
            _autoSettleTimer.Start();
        }
        catch (Exception error) when (error is DbException or IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
        {
            RetireAutoSettleTimer();
            AppDiagnostics.Event("sidebar.auto_settle.policy_read_failed", error);
        }
    }

    private void OnAutoSettleTick(object? sender, EventArgs args)
    {
        if (!ReferenceEquals(sender, _autoSettleTimer)) return;
        RunLocalAutoSettleSweep(DateTimeOffset.UtcNow);
    }

    private static bool NoLocalScheduleDatabase(string databasePath)
    {
        // File.Exists also returns false on certain access errors. Only an
        // actual missing file is evidence of an empty schedule catalog.
        try { _ = File.GetAttributes(databasePath + ".schedules.db"); return false; }
        catch (FileNotFoundException) { return true; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
        { return false; }
    }

    // Deterministic time argument keeps the same actual desktop path testable
    // without a wall-clock day. All admission checks remain in this method.
    internal int RunLocalAutoSettleSweep(DateTimeOffset now)
    {
        if (!Dispatcher.UIThread.CheckAccess() || !_autoSettleHostOpen || _autoSettleTimer is not { IsEnabled: true } ||
            _autoSettleSweepRunning || IsOrchestrationClosing || _hostLifetime.IsCancellationRequested ||
            PersistentEngine is not { } store) return 0;
        _autoSettleSweepRunning = true;
        try
        {
            var raw = store.ReadSetting(AutoSettlePolicy.SettingKey);
            if (raw is null || !AutoSettlePolicy.TryRead(raw, out var policy) || !policy.Enabled)
            {
                RetireAutoSettleTimer();
                return 0;
            }

            // The existing foreground schedule lease excludes background worker
            // admission. Never initialize/reconcile schedule storage here.
            if (_scheduleForegroundLease is null || _pollingSchedules || _activeScheduledTasks.Count != 0 ||
                ScheduledWorkerLease.IsHeld(store.DatabasePath, ScheduledWorkerRole.Worker)) return 0;
            IReadOnlyList<ScheduledTaskRecord> scheduled;
            if (_scheduleStore is { IsCompletedSuccessfully: true } scheduleStore)
                scheduled = scheduleStore.Result.List();
            else if (_scheduleStore is null && NoLocalScheduleDatabase(store.DatabasePath))
                scheduled = [];
            else return 0;
            // A stale schedule policy or unknown owner cannot authorize a write.
            if (scheduled.Any(task => string.IsNullOrWhiteSpace(task.ProjectId))) return 0;
            var scheduledProjects = scheduled.Select(task => task.ProjectId).ToHashSet(StringComparer.Ordinal);

            var candidates = Threads.Where(thread => thread.LastActivityAt is { } activity &&
                    !thread.IsSettled && policy.TryGetInactivityAnchor(activity, now, out _))
                .OrderBy(thread => thread.ThreadId, StringComparer.Ordinal).ToArray();
            var selected = candidates.Where(thread => _autoSettleCursor is null ||
                    StringComparer.Ordinal.Compare(thread.ThreadId, _autoSettleCursor) > 0)
                .Take(AutoSettleSweepLimit).ToArray();
            if (selected.Length == 0)
            {
                _autoSettleCursor = null;
                return 0;
            }

            var count = 0;
            var visited = 0;
            var began = Stopwatch.GetTimestamp();
            foreach (var thread in selected)
            {
                if (!_autoSettleHostOpen || IsOrchestrationClosing || _hostLifetime.IsCancellationRequested ||
                    visited > 0 && Stopwatch.GetElapsedTime(began) >= TimeSpan.FromMilliseconds(150)) break;
                visited++;
                _autoSettleCursor = thread.ThreadId;
                var index = Threads.IndexOf(thread);
                if (index < 0 || !ReferenceEquals(Threads[index], thread) ||
                    ActiveThread?.ThreadId == thread.ThreadId || SideThread?.ThreadId == thread.ThreadId ||
                    scheduledProjects.Contains(thread.ProjectId) || !CanOwnPassiveSettle(thread, out var project) ||
                    !AutoSettleEnabled(thread) || thread.IsPinned || _snoozes.ContainsKey(thread.ThreadId) ||
                    HasArchiveBlockingRun(thread) || Settings.ActionsFor(project).Any(action => action.RunOnSettle || action.StopOnSettle) ||
                    Terminals.Any(terminal => (terminal.InteractiveRoute ?? terminal.LifecycleRoute) is not { } route ||
                        route.ProjectId == project.Id) ||
                    _threadUiStates.GetValueOrDefault(thread.ThreadId) is { IsArchived: true } or
                        { IsPinned: true } or { IsSettled: true } or { SnoozedUntil: not null } or { WorktreePath: not null })
                    continue;

                // This transaction rechecks the exact opt-in revision, durable
                // owner, activity and eligibility. Never call generic SetSettled
                // (which may execute project lifecycle actions).
                if (store.ReadAutoSettleCandidate(thread) is not { } observed ||
                    observed.LastActivityAt is not { } durableActivity ||
                    !policy.TryGetInactivityAnchor(durableActivity, now, out _) ||
                    !ReferenceEquals(Threads[index], thread) ||
                    store.TryAutoSettleThread(observed, _threadUiStates.GetValueOrDefault(thread.ThreadId), raw, now)
                        is not { } settled) continue;
                _threadUiStates[thread.ThreadId] = settled;
                PublishSidebarThread(index, thread with { IsSettled = true });
                count++;
            }
            if (visited == selected.Length && selected.Length < AutoSettleSweepLimit) _autoSettleCursor = null;
            return count;
        }
        catch (Exception error) when (error is DbException or IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
        {
            AppDiagnostics.Event("sidebar.auto_settle.sweep_failed", error);
            return 0;
        }
        finally { _autoSettleSweepRunning = false; }
    }
}
