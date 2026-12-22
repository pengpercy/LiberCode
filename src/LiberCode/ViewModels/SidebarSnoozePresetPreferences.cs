using System.Data.Common;
using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Persistence;

namespace LiberCode.ViewModels;

public sealed partial class MainWindowViewModel
{
    internal bool TryReadSidebarSnoozePresets(out string? value)
    {
        value = null;
        if (IsOrchestrationClosing || IsScheduledWorker || IsImportedPreview || PersistentEngine is not { } store)
            return false;
        try
        {
            value = store.ReadSetting(SidebarSnoozePresets.SettingKey);
            return true;
        }
        catch (DbException) { return false; }
    }

    internal string? SaveSidebarSnoozePresets(string? expected, string value)
    {
        if (IsOrchestrationClosing || IsScheduledWorker || IsImportedPreview || PersistentEngine is not { } store)
            return UiText.T("无法保存暂缓预设。");
        try
        {
            return store.TryWriteSidebarSnoozePresets(expected, value) ? null
                : UiText.T("暂缓预设已在另一窗口更改。请关闭并重新打开。");
        }
        catch (DbException) { return UiText.T("无法保存暂缓预设。"); }
    }

    internal Action<DateTimeOffset>? CaptureSidebarPresetSnooze(ThreadRecord thread, string? expectedPreference)
    {
        if (IsStaticPreview || IsImportedPreview || PersistentEngine is not { } store ||
            !CanBulkSnooze(thread) || IsSnoozed(thread)) return null;
        var target = BulkSnoozeTarget(thread);
        var offerUndo = CanOfferUndo();
        if (!offerUndo && SidebarSnoozePresets.Read(expectedPreference) is null) return null;
        return until => _ = ParkSidebarThreadAsync(thread, until, () =>
        {
            if (IsOrchestrationClosing || !StillCurrent(target)) return false;
            try
            {
                // Once this exact path has been selected, a changed owner or a
                // failed write is not permission to try a less constrained write.
                SidebarSnoozeClaim? claim = null;
                SidebarSnoozeTarget applied;
                if (offerUndo)
                {
                    if (!ReferenceEquals(PersistentEngine, store) || !CanOfferUndo() ||
                        store.SnoozeSidebarPresetWithUndo(target, until, expectedPreference) is not { } accepted) return false;
                    claim = accepted;
                    applied = accepted.Applied;
                }
                else
                {
                    if (expectedPreference is null ||
                        store.SnoozeSidebarPreset(target, until, expectedPreference) is not { } legacy) return false;
                    applied = legacy;
                }
                ApplyBulkSnoozeTarget(applied);
                ScheduleThreadSnoozeExpiry();
                UpdateThreadRows();
                if (claim is not null) OfferSidebarSnoozeUndo([claim]);
                return true;
            }
            catch (DbException)
            {
                AttachmentFeedback = UiText.T("无法更新暂缓时间，请重试。");
                return false;
            }
        });

        bool CanOfferUndo() => thread.Status == ThreadStatus.Idle && target.State?.SnoozedUntil is null &&
            !IsSearchingThreads && !IsScheduledWorker && !IsBatchSelection && IsSidebarOpen &&
            IsCurrentSidebarSnoozeSource(thread);
    }

    private bool HasSidebarSnoozeApproval(string id) =>
        _pendingActions.GetValueOrDefault(id) is { IsApproval: true, DecisionSubmitted: false } ||
        _pendingActions.Count > 0 && _delegations.ListByParent(id).Any(task =>
            ProjectChildApproval(task) is { DecisionSubmitted: false });

    private bool CanSnoozeOwnedQuestion(ThreadRecord thread) =>
        !IsStaticPreview && !IsOrchestrationClosing && !IsScheduledWorker && !IsImportedPreview &&
        PersistentEngine is not null && thread is { LocalSideChatParentId: null, ImportedConversation: null,
            IsPinned: false, IsSettled: false, Status: ThreadStatus.Running or ThreadStatus.Waiting } &&
        IsAvailableLocalThread(thread) && IsInSidebarSearchScope(thread) && !IsSnoozed(thread) &&
        ComposerStopOwner(thread.ThreadId) is { IsCancellationRequested: false } &&
        _providerQuestions.GetValueOrDefault(thread.ThreadId) is { Request.IsPending: true } &&
        !_pendingActions.ContainsKey(thread.ThreadId) && !_delegations.ListByParent(thread.ThreadId).Any(task => task.IsActive);

    internal Action<DateTimeOffset>? CaptureSidebarQuestionSnooze(ThreadRecord thread)
    {
        var id = thread.ThreadId;
        if (!IsCurrentSidebarSnoozeSource(thread) || !CanSnoozeOwnedQuestion(thread) ||
            PersistentEngine is not { } store || !TryReadSidebarSnoozePresets(out var preference) ||
            ComposerStopOwner(id) is not { } run ||
            _providerQuestions.GetValueOrDefault(id) is not { Request.IsPending: true } question) return null;
        var target = BulkSnoozeTarget(thread);
        return until =>
        {
            var current = Threads.FirstOrDefault(row => row.ThreadId == id);
            if (current is null || !CanSnoozeOwnedQuestion(current) || BulkSnoozeTarget(current) != target ||
                !ReferenceEquals(ComposerStopOwner(id), run) ||
                !ReferenceEquals(_providerQuestions.GetValueOrDefault(id), question)) return;
            try
            {
                if (store.SnoozeSidebarPendingQuestion(target, until, preference,
                    write => question.Request.CommitSnoozeWhilePending(() => !run.IsCancellationRequested && write()))
                    is not { } applied) return;
                ApplyBulkSnoozeTarget(applied);
                ScheduleThreadSnoozeExpiry();
                UpdateThreadRows();
            }
            catch (DbException)
            {
                AttachmentFeedback = UiText.T("无法更新暂缓时间，请重试。");
            }
        };
    }

    internal bool IsCurrentSidebarSnoozeSource(ThreadRecord thread) =>
        !IsOrchestrationClosing && !IsScheduledWorker && !IsImportedPreview &&
        Threads.Any(candidate => ReferenceEquals(candidate, thread)) && IsInSidebarSearchScope(thread) &&
        !IsSnoozed(thread) && !HasSidebarSnoozeApproval(thread.ThreadId) &&
        (!IsRunning(thread) || CanSnoozeOwnedQuestion(thread));
}
