using System.Data.Common;
using CommunityToolkit.Mvvm.Input;
using LiberCode.Contracts;
using LiberCode.Core.Persistence;

namespace LiberCode.ViewModels;

public sealed partial class MainWindowViewModel
{
    private sealed record BulkSettleTarget(ThreadRecord Thread, ProjectOption Project, ThreadUiState State);
    private sealed record BulkSettleOffer(SqliteOrchestrationEngine Store, long Visit, object Token,
        SidebarBulkSettleUndoReceipt Receipt, BulkSettleTarget[] Targets);

    private BulkSettleOffer? _bulkSettleOffer;
    private (long Visit, string Text)? _bulkSettleFeedback;
    public bool HasSidebarBulkSettleUndo => _bulkSettleOffer is not null;
    public object? SidebarBulkSettleUndoToken => _bulkSettleOffer?.Token;
    public string? SidebarBulkSettleNotice => _bulkSettleOffer is { } offer
        ? string.Format(UiText.T("已收尾 {0} 个会话"), offer.Targets.Length) : null;

    internal Action? CaptureSidebarBulkSettle(IReadOnlyList<ThreadRecord> batch)
    {
        var visit = ComposerDraftVisit;
        if (PersistentEngine is not { } store || !OwnsBulkUnpinVisit(store, visit) ||
            batch.Count is < 2 or > 8 || !_batchSelection.SetEquals(batch.Select(thread => thread.ThreadId)))
            return null;
        var targets = new List<BulkSettleTarget>(batch.Count);
        var now = DateTimeOffset.UtcNow;
        foreach (var thread in batch)
        {
            if (!CanOwnPassiveSettle(thread, out var project) ||
                thread is not { IsSettled: false, ForkedFrom: null, IsBorrowedWorktree: false } ||
                thread.Status is not (ThreadStatus.Idle or ThreadStatus.Completed or ThreadStatus.Interrupted or
                    ThreadStatus.Failed or ThreadStatus.Cancelled) ||
                ActiveThread?.ThreadId == thread.ThreadId || SideThread?.ThreadId == thread.ThreadId ||
                _threadUiStates.GetValueOrDefault(thread.ThreadId) is not
                    { IsSettled: false, IsArchived: false, SettledAt: null, WorktreePath: null } expected ||
                expected.IsPinned != thread.IsPinned || expected.IsPinned && expected.SortIndex is null ||
                !expected.IsPinned && expected.SnoozedUntil is null || expected.SnoozedUntil <= now ||
                _sidebarActiveGroups?.Projects.Any(group => group.ProjectId == thread.ProjectId &&
                    group.Members.Any(member => member.ThreadId == thread.ThreadId)) == true ||
                targets.Count > 0 && !ReferenceEquals(targets[0].Project, project))
                return null;
            targets.Add(new(thread, project, expected));
        }

        // The complete workspace projection is already loaded from this store (not just
        // the filtered sidebar). A known oversized project never acquires a receipt.
        // The store still checks the cap against the actual transaction snapshot.
        if (Threads.Where(thread => thread.ProjectId == targets[0].Thread.ProjectId)
            .Select(thread => thread.ThreadId).Distinct(StringComparer.Ordinal)
            .Take(SqliteOrchestrationEngine.PassiveSettleShelfCapacity + 1).Count() >
            SqliteOrchestrationEngine.PassiveSettleShelfCapacity) return null;

        var ids = targets.Select(target => target.Thread.ThreadId).ToHashSet(StringComparer.Ordinal);
        if (ids.Count != targets.Count) return null;
        var used = false;
        return () =>
        {
            if (used) return;
            used = true;
            if (!OwnsBulkUnpinVisit(store, visit)) return;
            var indices = targets.Select(ExactBulkSettleIndex).ToArray();
            if (!_batchSelection.SetEquals(ids) || indices.Any(index => index < 0))
            {
                ShowBulkSettleUnchanged(visit);
                return;
            }
            try
            {
                if (store.TrySettleSidebarThreadsWithUndo(targets.Select(target => (target.Thread, target.State)).ToArray())
                    is not { } receipt)
                {
                    ShowBulkSettleUnchanged(visit);
                    return;
                }
                var applied = new List<BulkSettleTarget>(targets.Count);
                for (var i = 0; i < targets.Count; i++)
                {
                    var target = targets[i];
                    var next = target.Thread with { IsPinned = false, IsSettled = true };
                    var state = receipt.Applied[next.ThreadId];
                    _batchSelection.Remove(next.ThreadId);
                    ApplyBulkSettleRow(indices[i], next, state);
                    applied.Add(target with { Thread = next, State = state });
                }
                ScheduleThreadSnoozeExpiry();
                UpdateThreadRows();
                DismissSidebarSettleUndo();
                ClearBulkSettleFeedback(visit);
                SetBulkSettleOffer(new(store, visit, new object(), receipt, applied.ToArray()));
            }
            catch (DbException) { ShowBulkSettleUnchanged(visit); } // Never fall back to the ordinary writer.
        };
    }

    private void ShowBulkSettleUnchanged(long visit)
    {
        var text = UiText.T("无法批量收尾，会话未更改。请重新打开菜单后再试。");
        _bulkSettleFeedback = (visit, text);
        AttachmentFeedback = text;
    }

    private void ClearBulkSettleFeedback(long visit)
    {
        if (_bulkSettleFeedback is not { } feedback || feedback.Visit != visit) return;
        _bulkSettleFeedback = null;
        if (string.Equals(AttachmentFeedback, feedback.Text, StringComparison.Ordinal))
            AttachmentFeedback = "";
    }

    private int ExactBulkSettleIndex(BulkSettleTarget target)
    {
        if (ActiveThread?.ThreadId == target.Thread.ThreadId || SideThread?.ThreadId == target.Thread.ThreadId ||
            !CanOwnPassiveSettle(target.Thread, out var project) || !ReferenceEquals(project, target.Project) ||
            _threadUiStates.GetValueOrDefault(target.Thread.ThreadId) != target.State) return -1;
        for (var i = 0; i < Threads.Count; i++)
            if (ReferenceEquals(Threads[i], target.Thread)) return i;
        return -1;
    }

    private void ApplyBulkSettleRow(int index, ThreadRecord thread, ThreadUiState state)
    {
        _threadUiStates[thread.ThreadId] = state;
        if (state.SnoozedUntil is { } until) _snoozes[thread.ThreadId] = until;
        else _snoozes.Remove(thread.ThreadId);
        if (_sidebarUnpinClaim?.Thread.ThreadId == thread.ThreadId) SetSidebarUnpinClaim(null);
        Threads[index] = thread;
    }

    private void SetBulkSettleOffer(BulkSettleOffer? offer)
    {
        _bulkSettleOffer = offer;
        OnPropertyChanged(nameof(HasSidebarBulkSettleUndo));
        OnPropertyChanged(nameof(SidebarBulkSettleUndoToken));
        OnPropertyChanged(nameof(SidebarBulkSettleNotice));
    }

    [RelayCommand]
    private void DismissSidebarBulkSettleUndo(object? token)
    {
        if (_bulkSettleOffer is { } offer && ReferenceEquals(token, offer.Token)) SetBulkSettleOffer(null);
    }

    [RelayCommand]
    private void UndoSidebarBulkSettle(object? token)
    {
        if (_bulkSettleOffer is not { } offer || !ReferenceEquals(token, offer.Token)) return;
        SetBulkSettleOffer(null);
        if (!OwnsBulkUnpinVisit(offer.Store, offer.Visit) || IsBatchSelection) return;
        var current = offer.Targets.Select(target => (Target: target, Index: ExactBulkSettleIndex(target)))
            .Where(item => item.Index >= 0).ToArray();
        try
        {
            var restored = offer.Store.TryUndoSidebarBulkSettle(offer.Receipt,
                current.Select(item => item.Target.Thread.ThreadId).ToHashSet(StringComparer.Ordinal));
            foreach (var (target, index) in current)
                if (restored.TryGetValue(target.Thread.ThreadId, out var state))
                    ApplyBulkSettleRow(index, target.Thread with { IsSettled = false, IsPinned = state.IsPinned }, state);
            ScheduleThreadSnoozeExpiry();
            UpdateThreadRows();
        }
        catch (DbException) { /* A stale or denied offer is not retried. */ }
    }
}
