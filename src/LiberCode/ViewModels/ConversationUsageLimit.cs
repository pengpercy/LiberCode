using System.Collections.Specialized;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.Input;
using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Persistence;
using LiberCode.Helpers;

namespace LiberCode.ViewModels;

public sealed partial class MainWindowViewModel
{
    private DispatcherTimer? _usageLimitTimer;
    private bool _usageLimitTickRunning;
    private readonly UsageLimitRecoveryWakeGate _usageLimitWakeGate = new();
    private bool _usageLimitBannerVisible;
    private string _usageLimitBannerText = "";
    private string _usageLimitResumeLabel = "";
    private string _usageLimitSnoozeLabel = "";
    public bool UsageLimitBannerVisible => _usageLimitBannerVisible;
    public string UsageLimitBannerText => _usageLimitBannerText;
    public bool UsageLimitResumeVisible => _usageLimitResumeLabel.Length > 0;
    public string UsageLimitResumeLabel => _usageLimitResumeLabel;
    public bool UsageLimitSnoozeVisible => _usageLimitSnoozeLabel.Length > 0;
    public string UsageLimitSnoozeLabel => _usageLimitSnoozeLabel;

    private const string WaitingForUsageReset = "已达到用量限制。请在 {0} 后重试。";
    private const string UsageLimitNoReset = "已达到用量限制。提供方未报告恢复时间。";

    private static bool HasLatestUsageFailure(ThreadRecord thread) =>
        !thread.IsSettled &&
        thread.Turns.LastOrDefault()?.Execution is { Status: ThreadStatus.Failed, UsageLimit: not null } execution &&
        execution.Selection == thread.Selection;

    private static bool IsLatestUsageFailure(ThreadRecord thread) =>
        thread.Status == ThreadStatus.Failed && HasLatestUsageFailure(thread);

    private bool UsageLimitBlocksAutomaticWork(string threadId) =>
        Threads.FirstOrDefault(thread => thread.ThreadId == threadId) is { } thread && HasLatestUsageFailure(thread);

    internal void RefreshUsageLimitBanner()
    {
        var visible = false;
        string text = "", resume = "", snooze = "";
        var now = DateTimeOffset.UtcNow;
        if (ActiveThread is { } thread && IsLatestUsageFailure(thread) && !_archivedThreads.Contains(thread.ThreadId) &&
            !_liveRuns.ContainsKey(thread.ThreadId) &&
            thread.Turns[^1].Execution?.UsageLimit is { } limit)
        {
            visible = true;
            text = limit.ResetAt is { } deadline
                ? TimelineWorkText.Format(WaitingForUsageReset, ChatTurnViewModel.FormatUsageLimitReset(deadline, now, TimeZoneInfo.Local))
                : UiText.T(UsageLimitNoReset);
            if (PersistentEngine is { } store && UsageLimitRecoveryPolicy.GetCandidate(thread, now) is { } candidate)
            {
                try
                {
                    var state = store.ReadUsageLimitRecovery(candidate);
                    if (state.Consumed)
                        text = UiText.T("未确认续跑消息已发送。为避免重复，请手动继续。");
                    if (!state.Consumed && candidate.Anchor is not null)
                        resume = UiText.T((state.AutoResume ?? Settings.AutoResumeLimitedThreads) ? "取消自动续跑" :
                            candidate.ResetAt <= now ? "立即继续" : "限额重置后继续");
                    if (candidate.ResetAt > now)
                    {
                        if (!IsSnoozed(thread)) snooze = UiText.T("休眠至限额重置");
                        else if (state.SnoozeConfigured && _snoozes.GetValueOrDefault(thread.ThreadId) == candidate.ResetAt)
                            snooze = UiText.T("立即唤醒");
                    }
                }
                catch (Exception error) { AppDiagnostics.Event("conversation.usage_limit.state_read_failed", error); }
            }
        }
        SetProperty(ref _usageLimitBannerVisible, visible, nameof(UsageLimitBannerVisible));
        SetProperty(ref _usageLimitBannerText, text, nameof(UsageLimitBannerText));
        if (SetProperty(ref _usageLimitResumeLabel, resume, nameof(UsageLimitResumeLabel)))
            OnPropertyChanged(nameof(UsageLimitResumeVisible));
        if (SetProperty(ref _usageLimitSnoozeLabel, snooze, nameof(UsageLimitSnoozeLabel)))
            OnPropertyChanged(nameof(UsageLimitSnoozeVisible));
    }

    private void OnUsageLimitThreadProjectionChanged(object? sender, NotifyCollectionChangedEventArgs change)
    {
        if (change.Action == NotifyCollectionChangedAction.Move) return;
        var now = DateTimeOffset.UtcNow;
        IEnumerable<UsageLimitRecoveryCandidate> Candidates(System.Collections.IList? records) =>
            records?.OfType<ThreadRecord>().Select(thread => UsageLimitRecoveryPolicy.GetCandidate(thread, now))
                .OfType<UsageLimitRecoveryCandidate>() ?? [];
        if (change.Action == NotifyCollectionChangedAction.Reset ||
            !Candidates(change.OldItems).SequenceEqual(Candidates(change.NewItems)))
            InvalidateUsageLimitRecovery();
    }

    private void InvalidateUsageLimitRecovery()
    {
        _usageLimitWakeGate.Invalidate();
        ScheduleUsageLimitRecovery();
    }

    private void ScheduleUsageLimitRecovery()
    {
        if (PersistentEngine is null || IsScheduledWorker || IsOrchestrationClosing) return;
        var now = DateTimeOffset.UtcNow;
        if (Threads.Any(thread => IsLatestUsageFailure(thread) && !_archivedThreads.Contains(thread.ThreadId) &&
                UsageLimitRecoveryPolicy.GetCandidate(thread, now) is not null))
        {
            if (_usageLimitTimer is null)
            {
                _usageLimitTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
                _usageLimitTimer.Tick += (_, _) => _ = CheckUsageLimitRecoveryAsync();
            }
            if (!_usageLimitTimer.IsEnabled) _usageLimitTimer.Start();
        }
        else _usageLimitTimer?.Stop();
    }

    private async Task CheckUsageLimitRecoveryAsync()
    {
        if (_usageLimitTickRunning || IsOrchestrationClosing || PersistentEngine is not { } store) return;
        var now = DateTimeOffset.UtcNow;
        if (!_usageLimitWakeGate.TryBegin(now, out var revision, out var invalidated)) return;

        DateTimeOffset? nextWake = null;
        void WakeAt(DateTimeOffset time)
        {
            if (nextWake is null || time < nextWake) nextWake = time;
        }

        _usageLimitTickRunning = true;
        try
        {
            foreach (var thread in Threads.Where(IsLatestUsageFailure).ToArray())
            {
                if (IsOrchestrationClosing || _archivedThreads.Contains(thread.ThreadId) ||
                    UsageLimitRecoveryPolicy.GetCandidate(thread, now) is not { } candidate) continue;
                var due = candidate.ResetAt <= now;
                if (!due)
                {
                    WakeAt(candidate.ResetAt);
                    if (!invalidated || !Settings.SnoozeLimitedThreads) continue;
                }
                else if (candidate.Anchor is null) continue;
                if (_liveRuns.ContainsKey(thread.ThreadId))
                {
                    if (due) WakeAt(now.AddSeconds(5));
                    continue;
                }
                var state = store.ReadUsageLimitRecovery(candidate);
                if (Settings.SnoozeLimitedThreads && !state.SnoozeConfigured && candidate.ResetAt > now &&
                    store.TryMarkUsageLimitSnooze(candidate, now))
                    ApplyUsageLimitSnooze(thread, candidate.ResetAt);
                if (!due || state.Consumed) continue;
                if (!(state.AutoResume ?? Settings.AutoResumeLimitedThreads))
                {
                    // A different database handle may persist an explicit choice even after
                    // this deadline scan. Keep a slow retry for unclaimed, due receipts only.
                    WakeAt(now.AddMinutes(1));
                    continue;
                }
                // A busy/blocked route has not consumed its durable receipt; keep retrying.
                WakeAt(now.AddSeconds(5));
                // RunProviderTurnsAsync registers the live owner synchronously before its first await.
                // Do not serialize unrelated candidate conversations behind a long streamed reply.
                var dispatch = DispatchUsageLimitRecoveryAsync(candidate, now);
                if (dispatch.IsCompleted) await dispatch;
                else _ = ObserveUsageLimitDispatchAsync(dispatch);
            }
        }
        catch (Exception error)
        {
            AppDiagnostics.Event("conversation.usage_limit.recovery_tick_failed", error);
            // Retry a failed sweep even if it never reached the deadline calculation.
            WakeAt(now.AddSeconds(5));
            if (invalidated) _usageLimitWakeGate.Invalidate();
        }
        finally
        {
            _usageLimitWakeGate.Record(revision, nextWake);
            _usageLimitTickRunning = false;
            RefreshUsageLimitBanner();
            ScheduleUsageLimitRecovery();
        }
    }

    private static async Task ObserveUsageLimitDispatchAsync(Task<bool> dispatch)
    {
        try { await dispatch; }
        catch (Exception error) { AppDiagnostics.Event("conversation.usage_limit.dispatch_failed", error); }
    }

    private void ApplyUsageLimitSnooze(ThreadRecord thread, DateTimeOffset? until)
    {
        if (until is { } deadline) _snoozes[thread.ThreadId] = deadline;
        else _snoozes.Remove(thread.ThreadId);
        if (_threadUiStates.TryGetValue(thread.ThreadId, out var state))
            _threadUiStates[thread.ThreadId] = state with { SnoozedUntil = until };
        ScheduleThreadSnoozeExpiry();
        UpdateThreadRows();
    }

    [RelayCommand]
    private void ToggleUsageLimitResume()
    {
        var now = DateTimeOffset.UtcNow;
        if (ActiveThread is not { } thread || PersistentEngine is not { } store ||
            UsageLimitRecoveryPolicy.GetCandidate(thread, now) is not { Anchor: not null } candidate) return;
        try
        {
            var state = store.ReadUsageLimitRecovery(candidate);
            var arm = !(state.AutoResume ?? Settings.AutoResumeLimitedThreads);
            if (!state.Consumed && store.TrySetUsageLimitAutoResume(candidate, arm, now) && arm && candidate.ResetAt <= now)
                _ = ObserveUsageLimitDispatchAsync(DispatchUsageLimitRecoveryAsync(candidate, now));
        }
        catch (Exception error) { AppDiagnostics.Event("conversation.usage_limit.preference_write_failed", error); }
        RefreshUsageLimitBanner();
        InvalidateUsageLimitRecovery();
    }

    [RelayCommand]
    private void ToggleUsageLimitSnooze()
    {
        var now = DateTimeOffset.UtcNow;
        if (ActiveThread is not { } thread || PersistentEngine is not { } store ||
            UsageLimitRecoveryPolicy.GetCandidate(thread, now) is not { } candidate || candidate.ResetAt <= now) return;
        try
        {
            if (IsSnoozed(thread))
            {
                if (store.TryWakeUsageLimitSnooze(candidate, now)) ApplyUsageLimitSnooze(thread, null);
            }
            else if (store.TryMarkUsageLimitSnooze(candidate, now, allowRearm: true))
                ApplyUsageLimitSnooze(thread, candidate.ResetAt);
        }
        catch (Exception error) { AppDiagnostics.Event("conversation.usage_limit.snooze_write_failed", error); }
        RefreshUsageLimitBanner();
        InvalidateUsageLimitRecovery();
    }

    internal async Task<bool> DispatchUsageLimitRecoveryAsync(UsageLimitRecoveryCandidate candidate, DateTimeOffset now)
    {
        if (candidate.Anchor is not { } anchor || candidate.ResetAt > now || IsOrchestrationClosing ||
            _hostLifetime.IsCancellationRequested || PersistentEngine is not { } store || IsScheduledWorker ||
            _archivedThreads.Contains(candidate.ThreadId) || _liveRuns.ContainsKey(candidate.ThreadId) ||
            _pendingActions.ContainsKey(candidate.ThreadId) || _queueEdit?.ThreadId == candidate.ThreadId ||
            _wakingParents.Contains(candidate.ThreadId) || HasRunningAgentChildren(candidate.ThreadId) ||
            _pendingPickerSelections.ContainsKey(candidate.ThreadId) ||
            store.GetThread(candidate.ThreadId) is not { } thread || IsSnoozed(thread) ||
            UsageLimitRecoveryPolicy.GetCandidate(thread, now) != candidate) return false;
        var state = store.ReadUsageLimitRecovery(candidate);
        if (state.Consumed || !(state.AutoResume ?? Settings.AutoResumeLimitedThreads)) return false;
        try
        {
            var route = RequireExecutionRoute(thread, candidate.Selection);
            if (!ProviderContinuationScope.IsSelectedEndpointReady(candidate.Selection, route.Provider)) return false;
        }
        catch (InvalidOperationException) { return false; }
        var submission = new ComposerSubmission(UsageLimitRecoveryPolicy.ContinuationPrompt, [],
            candidate.Selection.InstanceId, [], RuntimeCeiling: anchor.RuntimeMode, InteractionCeiling: anchor.InteractionMode)
        {
            UsageLimitRecovery = candidate,
            SuppressAutomaticWorkspaceRestore = true
        };
        await RunProviderTurnsAsync(thread, submission, [candidate.Selection]);
        return store.ReadUsageLimitRecovery(candidate).Consumed;
    }
}
