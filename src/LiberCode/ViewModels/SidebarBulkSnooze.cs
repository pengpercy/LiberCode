using System.Data.Common;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.Input;
using LiberCode.Contracts;
using LiberCode.Core.Persistence;
using LiberCode.Helpers;

namespace LiberCode.ViewModels;

public sealed partial class MainWindowViewModel
{
    private IDisposable? _bulkSnoozeDismiss;
    private IReadOnlyList<SidebarSnoozeClaim> _bulkSnoozeClaims = [];
    public bool HasBulkSnoozeUndo => _bulkSnoozeClaims.Count > 0;
    public object? BulkSnoozeIdentity { get; private set; }
    public string BulkSnoozeNotice => _bulkSnoozeClaims.Count == 1 ? UiText.T("已暂缓 1 个会话") :
        string.Format(UiText.T("已暂缓 {0} 个会话"), _bulkSnoozeClaims.Count);

    // Capture a single choice for the entire menu. A retired selection or a
    // rescheduled conversation must not be retargeted from the old menu.
    internal Action<DateTimeOffset>? CaptureBulkSnooze(IReadOnlyList<ThreadRecord> batch)
    {
        if (PersistentEngine is not { } store || IsStaticPreview || IsScheduledWorker || IsSearchingThreads ||
            batch.Count < 2 || !batch.All(CanBulkSnooze)) return null;
        var targets = batch.Select(BulkSnoozeTarget).ToArray();
        var visit = ComposerDraftVisit;
        var used = false;
        return until =>
        {
            if (used) return;
            used = true;
            if (IsOrchestrationClosing || visit != ComposerDraftVisit || IsSearchingThreads ||
                !ReferenceEquals(PersistentEngine, store) || !_batchSelection.SetEquals(targets.Select(t => t.ThreadId)) ||
                !targets.All(StillCurrent)) return;
            try
            {
                var changed = store.SnoozeSidebarThreads(targets, until);
                if (changed.Count == 0) return;
                foreach (var claim in changed)
                {
                    _batchSelection.Remove(claim.Applied.ThreadId);
                    ApplyBulkSnoozeTarget(claim.Applied);
                }
                RetireBulkUnpinRowsSnoozedBy(store, visit, changed);
                ScheduleThreadSnoozeExpiry();
                UpdateThreadRows();
                OfferSidebarSnoozeUndo(changed);
            }
            catch (DbException error)
            {
                AppDiagnostics.Event("sidebar.bulk_snooze_write_failed", error);
                AttachmentFeedback = UiText.T("无法更新暂缓时间，请重试。");
            }
        };
    }

    private void OfferSidebarSnoozeUndo(IReadOnlyList<SidebarSnoozeClaim> changed)
    {
        _bulkSnoozeDismiss?.Dispose();
        _bulkSnoozeClaims = changed;
        BulkSnoozeIdentity = new object();
        _bulkSnoozeDismiss = DispatcherTimer.RunOnce(() =>
        {
            if (ReferenceEquals(_bulkSnoozeClaims, changed)) DismissBulkSnooze();
        }, TimeSpan.FromSeconds(5));
        RefreshBulkSnoozeNotice();
    }

    private bool CanBulkSnooze(ThreadRecord thread) =>
        thread is { LocalSideChatParentId: null, ImportedConversation: null, IsPinned: false, IsSettled: false } &&
        IsAvailableLocalThread(thread) && IsInSidebarSearchScope(thread) && !IsRunning(thread) &&
        ComposerStopOwner(thread.ThreadId) is null && !_settlementLabels.ContainsKey(thread.ThreadId) &&
        !_pendingActions.ContainsKey(thread.ThreadId) && !_providerQuestions.ContainsKey(thread.ThreadId) &&
        !_delegations.ListByParent(thread.ThreadId).Any(t => t.IsActive);

    private SidebarSnoozeTarget BulkSnoozeTarget(ThreadRecord thread) =>
        new(thread.ThreadId, thread.ProjectId, thread.Status, thread.LastActivityAt, _threadUiStates.GetValueOrDefault(thread.ThreadId));

    private bool StillCurrent(SidebarSnoozeTarget target) =>
        Threads.FirstOrDefault(t => t.ThreadId == target.ThreadId) is { } current &&
        CanBulkSnooze(current) && BulkSnoozeTarget(current) == target;

    private void ApplyBulkSnoozeTarget(SidebarSnoozeTarget target)
    {
        if (target.State is { } state) _threadUiStates[target.ThreadId] = state;
        else _threadUiStates.Remove(target.ThreadId);
        if (target.State?.SnoozedUntil is { } wake) _snoozes[target.ThreadId] = wake;
        else _snoozes.Remove(target.ThreadId);
    }

    [RelayCommand]
    private void UndoBulkSnooze(object? identity)
    {
        if (!HasBulkSnoozeUndo || !ReferenceEquals(identity, BulkSnoozeIdentity) ||
            IsOrchestrationClosing || PersistentEngine is not { } store) return;
        var current = _bulkSnoozeClaims.Where(c => StillCurrent(c.Applied)).ToArray();
        try
        {
            var result = store.UndoSidebarSnooze(current);
            DismissBulkSnooze();
            foreach (var target in result.Restored) ApplyBulkSnoozeTarget(target);
            foreach (var claim in current)
            {
                var target = claim.Applied;
                if (result.PeerDeadlines.TryGetValue(target.ThreadId, out var wake) &&
                    target.State is { } state && StillCurrent(target))
                    ApplyBulkSnoozeTarget(target with { State = state with { SnoozedUntil = wake } });
            }
            ScheduleThreadSnoozeExpiry();
            UpdateThreadRows();
        }
        catch (DbException error)
        {
            AppDiagnostics.Event("sidebar.bulk_snooze_undo_failed", error);
            AttachmentFeedback = UiText.T("无法更新暂缓时间，请重试。");
        }
    }

    [RelayCommand]
    private void DismissBulkSnooze()
    {
        if (!HasBulkSnoozeUndo) return;
        _bulkSnoozeDismiss?.Dispose();
        _bulkSnoozeDismiss = null;
        _bulkSnoozeClaims = [];
        BulkSnoozeIdentity = null;
        RefreshBulkSnoozeNotice();
    }

    private void RefreshBulkSnoozeNotice()
    {
        OnPropertyChanged(nameof(BulkSnoozeIdentity));
        OnPropertyChanged(nameof(HasBulkSnoozeUndo));
        OnPropertyChanged(nameof(BulkSnoozeNotice));
    }
}
