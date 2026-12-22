using System.Data.Common;
using System.Diagnostics;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.Input;
using LiberCode.Contracts;
using LiberCode.Core.Persistence;

namespace LiberCode.ViewModels;

public sealed partial class MainWindowViewModel
{
    private const int SidebarBulkUnpinMaximum = 8;
    private sealed record BulkUnpinTarget(ThreadRecord Thread, ProjectOption Project, ThreadUiState Expected);
    private sealed record BulkUnpinApplied(ThreadRecord Thread, ProjectOption Project, SidebarUnpinUndoReceipt Receipt);
    private sealed record BulkUnpinNotice(string Token, SqliteOrchestrationEngine Store, long Visit, long OfferedAt,
        IReadOnlyList<BulkUnpinApplied> Applied, string Text);

    private BulkUnpinNotice? _sidebarBulkUnpin;
    private IDisposable? _sidebarBulkUnpinExpiry;

    public bool HasSidebarBulkUnpinNotice => _sidebarBulkUnpin is not null;
    public bool HasSidebarBulkUnpinUndo => _sidebarBulkUnpin is { Applied.Count: > 0 };
    public string? SidebarBulkUnpinToken => _sidebarBulkUnpin?.Token;
    public string? SidebarBulkUnpinNotice => _sidebarBulkUnpin?.Text;

    private bool OwnsBulkUnpinVisit(SqliteOrchestrationEngine store, long visit) =>
        !IsStaticPreview && !IsImportedPreview && !IsScheduledWorker && !IsOrchestrationClosing &&
        IsSidebarOpen && !IsSearchingThreads && !IsSettingsOpen && !IsOverlayOpen && !IsModelPickerOpen &&
        ReferenceEquals(PersistentEngine, store) && ComposerDraftVisit == visit;

    private bool CanOwnBulkUnpinThread(ThreadRecord thread, out ProjectOption project) =>
        CanOwnPassiveSettle(thread, out project) && !thread.IsSettled &&
        thread is { ForkedFrom: null, IsBorrowedWorktree: false } &&
        thread.Status is ThreadStatus.Idle or ThreadStatus.Completed or ThreadStatus.Interrupted or
            ThreadStatus.Failed or ThreadStatus.Cancelled;

    internal Action? CaptureSidebarBulkUnpin(IReadOnlyList<ThreadRecord> batch)
    {
        var visit = ComposerDraftVisit;
        if (PersistentEngine is not { } store || !OwnsBulkUnpinVisit(store, visit) ||
            batch.Count is < 2 or > SidebarBulkUnpinMaximum ||
            !_batchSelection.SetEquals(batch.Select(thread => thread.ThreadId))) return null;

        var targets = new List<BulkUnpinTarget>(batch.Count);
        foreach (var thread in batch)
            if (thread.IsPinned && CanOwnBulkUnpinThread(thread, out var project) &&
                _threadUiStates.GetValueOrDefault(thread.ThreadId) is
                    { IsPinned: true, IsSettled: false, IsArchived: false, WorktreePath: null, SnoozedUntil: null } expected)
                targets.Add(new(thread, project, expected));
        if (targets.Count == 0) return null;

        var selected = batch.Select(thread => thread.ThreadId).ToArray();
        var used = false;
        return () =>
        {
            if (used) return;
            used = true;
            if (!OwnsBulkUnpinVisit(store, visit) || !_batchSelection.SetEquals(selected)) return;

            var applied = new List<BulkUnpinApplied>(targets.Count);
            foreach (var target in targets)
            {
                if (!OwnsBulkUnpinVisit(store, visit)) break;
                if (!_batchSelection.Contains(target.Thread.ThreadId)) continue;
                var index = ExactBulkUnpinIndex(target.Thread, target.Project, target.Expected);
                if (index < 0) continue;
                SidebarUnpinUndoReceipt? receipt;
                try { receipt = store.TryUnpinSidebarThreadWithUndo(target.Thread, target.Expected); }
                catch (DbException) { break; }
                if (receipt is not { } accepted) continue;

                // Publish only actual winners, through the same non-writing
                // presentation path used by the single-row receipt.
                var unpinned = target.Thread with { IsPinned = false };
                _threadUiStates[unpinned.ThreadId] = accepted.Unpinned;
                _batchSelection.Remove(unpinned.ThreadId);
                applied.Add(new(unpinned, target.Project, accepted));
                PublishSidebarThread(index, unpinned);
            }
            if (OwnsBulkUnpinVisit(store, visit))
                SetSidebarBulkUnpin(new(Guid.NewGuid().ToString("N"), store, visit, Stopwatch.GetTimestamp(),
                    applied, string.Format(UiText.T("已取消置顶 {0} 个会话，跳过 {1} 个"), applied.Count, selected.Length - applied.Count)));
        };
    }

    private void RetireBulkUnpinRowsSnoozedBy(SqliteOrchestrationEngine store, long visit,
        IReadOnlyList<SidebarSnoozeClaim> changed)
    {
        if (_sidebarBulkUnpin is not { Applied.Count: > 0 } notice ||
            !ReferenceEquals(store, notice.Store) || notice.Visit != visit || !OwnsBulkUnpinVisit(store, visit)) return;
        var remaining = notice.Applied.Where(row => !changed.Any(snooze =>
            snooze.Prior.ThreadId == row.Thread.ThreadId && snooze.Prior.ProjectId == row.Project.Id &&
            snooze.Prior.State == row.Receipt.Unpinned)).ToArray();
        if (remaining.Length == notice.Applied.Count) return;
        if (remaining.Length == 0)
        {
            SetSidebarBulkUnpin(null);
            return;
        }

        // Keep the same undo authority and monotonic deadline for unrelated pins.
        // The text describes what can still be undone, not what originally changed.
        SetSidebarBulkUnpin(notice with
        {
            Applied = remaining,
            Text = remaining.Length == 1 ? UiText.T("可恢复置顶 1 个会话") :
                string.Format(UiText.T("可恢复置顶 {0} 个会话"), remaining.Length)
        });
    }

    private int ExactBulkUnpinIndex(ThreadRecord thread, ProjectOption project, ThreadUiState state)
    {
        if (!CanOwnBulkUnpinThread(thread, out var currentProject) || !ReferenceEquals(project, currentProject) ||
            _threadUiStates.GetValueOrDefault(thread.ThreadId) != state) return -1;
        for (var index = 0; index < Threads.Count; index++)
            if (ReferenceEquals(Threads[index], thread)) return index;
        return -1;
    }

    private void SetSidebarBulkUnpin(BulkUnpinNotice? notice)
    {
        _sidebarBulkUnpinExpiry?.Dispose();
        _sidebarBulkUnpinExpiry = null;
        _sidebarBulkUnpin = notice;
        if (notice is not null) ExpireSidebarBulkUnpin(notice);
        OnPropertyChanged(nameof(HasSidebarBulkUnpinNotice));
        OnPropertyChanged(nameof(HasSidebarBulkUnpinUndo));
        OnPropertyChanged(nameof(SidebarBulkUnpinToken));
        OnPropertyChanged(nameof(SidebarBulkUnpinNotice));
    }

    private void ExpireSidebarBulkUnpin(BulkUnpinNotice notice)
    {
        if (!ReferenceEquals(_sidebarBulkUnpin, notice)) return;
        var delay = SidebarUnpinLifetime - Stopwatch.GetElapsedTime(notice.OfferedAt);
        if (delay <= TimeSpan.Zero)
        {
            SetSidebarBulkUnpin(null);
            return;
        }
        _sidebarBulkUnpinExpiry = DispatcherTimer.RunOnce(
            () => ExpireSidebarBulkUnpin(notice), delay, DispatcherPriority.Background);
    }

    [RelayCommand]
    private void DismissSidebarBulkUnpin(string? token)
    {
        if (_sidebarBulkUnpin is { } notice && notice.Token == token)
            SetSidebarBulkUnpin(null);
    }

    [RelayCommand]
    private void UndoSidebarBulkUnpin(string? token)
    {
        if (_sidebarBulkUnpin is not { Applied.Count: > 0 } notice || notice.Token != token) return;
        // Consume before the first update can reenter the mounted sidebar.
        SetSidebarBulkUnpin(null);
        if (Stopwatch.GetElapsedTime(notice.OfferedAt) >= SidebarUnpinLifetime ||
            !OwnsBulkUnpinVisit(notice.Store, notice.Visit)) return;

        var restoredCount = 0;
        foreach (var row in notice.Applied)
        {
            if (!OwnsBulkUnpinVisit(notice.Store, notice.Visit)) break;
            var index = ExactBulkUnpinIndex(row.Thread, row.Project, row.Receipt.Unpinned);
            if (index < 0) continue;
            ThreadUiState? restored;
            try { restored = notice.Store.TryUndoSidebarUnpin(row.Receipt); }
            catch (DbException) { break; }
            if (restored is not { } accepted) continue;

            _threadUiStates[row.Thread.ThreadId] = accepted;
            PublishSidebarThread(index, row.Thread with { IsPinned = accepted.IsPinned });
            restoredCount++;
        }

        if (_sidebarBulkUnpin is null && OwnsBulkUnpinVisit(notice.Store, notice.Visit))
            SetSidebarBulkUnpin(new(Guid.NewGuid().ToString("N"), notice.Store, notice.Visit, Stopwatch.GetTimestamp(),
                [], string.Format(UiText.T("已恢复置顶 {0} 个会话，跳过 {1} 个"), restoredCount, notice.Applied.Count - restoredCount)));
    }
}
