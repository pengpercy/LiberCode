using System.Data.Common;
using System.Diagnostics;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.Input;
using LiberCode.Contracts;
using LiberCode.Core.Persistence;

namespace LiberCode.ViewModels;

public sealed partial class MainWindowViewModel
{
    private sealed record SidebarSettleClaim(ThreadRecord Thread, ProjectOption Project, SidebarSettleUndoReceipt Receipt);
    private SidebarSettleClaim? _sidebarSettleClaim;

    public bool HasSidebarSettleUndo => _sidebarSettleClaim is not null;
    public string SidebarSettleNotice => UiText.T("会话已收尾");

    // Null means this ordinary Settle route is outside the passive Undo scope;
    // false means the exact passive write was denied and must not be retried as
    // an unguarded settle. No project lifecycle action runs on this path.
    private bool? TryPassiveSidebarSettleWithUndo(ThreadRecord source)
    {
        if (PersistentEngine is not { } store || IsStaticPreview || IsImportedPreview || IsScheduledWorker ||
            IsOrchestrationClosing || !IsSidebarOpen || IsBatchSelection) return null;
        var index = Threads.ToList().FindIndex(thread => ReferenceEquals(thread, source));
        if (index < 0) return false;
        if (!CanOwnPassiveSettle(source, out var project) || source.IsSettled ||
            _threadUiStates.GetValueOrDefault(source.ThreadId) is not { WorktreePath: null } expected ||
            (!expected.IsPinned && expected.SnoozedUntil is null) ||
            expected.IsPinned && expected.SortIndex is null ||
            expected.SnoozedUntil <= DateTimeOffset.UtcNow) return null;
        try
        {
            if (store.TrySettleSidebarThreadWithUndo(source, expected, DateTimeOffset.UtcNow) is not { } receipt)
                return false;
            var settled = source with { IsSettled = true, IsPinned = false };
            _threadUiStates[source.ThreadId] = receipt.Settled;
            ApplySidebarSnooze(source.ThreadId, null);
            _sidebarSettleClaim = new(settled, project, receipt);
            OnPropertyChanged(nameof(HasSidebarSettleUndo));
            PublishSidebarThread(index, settled);
            return true;
        }
        catch (DbException) { return false; }
    }

    private bool CanOwnPassiveSettle(ThreadRecord thread, out ProjectOption project)
    {
        project = null!;
        if (Projects.FirstOrDefault(item => item.Id == thread.ProjectId) is not
            { IsRemote: false, IsArchived: false } owned || !IsSidebarRootThread(thread) ||
            !IsAvailableLocalThread(thread) || thread.LocalSideChatParentId is not null ||
            thread.ImportedConversation is not null || IsRunning(thread) || ComposerStopOwner(thread.ThreadId) is not null ||
            _settlementLabels.ContainsKey(thread.ThreadId) || _pendingActions.ContainsKey(thread.ThreadId) ||
            _providerQuestions.ContainsKey(thread.ThreadId) || _delegations.ListByParent(thread.ThreadId).Any(task => task.IsActive) ||
            _projectActionTerminals.Any(entry => entry.Key.Thread == thread.ThreadId)) return false;
        var policy = owned.Configuration;
        if (policy.WorktreeIdleDays > 0 || policy.WorktreeSettledDays > 0 || policy.CleanupDeletedWorktrees ||
            policy.CleanupIntegratedWorktrees || policy.CleanupUnchangedWorktrees ||
            !string.IsNullOrEmpty(policy.Workspace) ||
            policy.Actions.Any(action => action.RunOnSettle || action.StopOnSettle)) return false;
        project = owned;
        return true;
    }

    [RelayCommand]
    private void DismissSidebarSettleUndo()
    {
        if (_sidebarSettleClaim is null) return;
        _sidebarSettleClaim = null;
        OnPropertyChanged(nameof(HasSidebarSettleUndo));
    }

    [RelayCommand]
    private void UndoSidebarSettle()
    {
        if (_sidebarSettleClaim is not { } claim) return;
        DismissSidebarSettleUndo();
        if (PersistentEngine is not { } store || IsOrchestrationClosing || !IsSidebarOpen || IsSearchingThreads ||
            IsBatchSelection || IsSettingsOpen || IsOverlayOpen ||
            !CanOwnPassiveSettle(claim.Thread, out var project) || !ReferenceEquals(project, claim.Project) ||
            _threadUiStates.GetValueOrDefault(claim.Thread.ThreadId) != claim.Receipt.Settled) return;
        var index = Threads.ToList().FindIndex(thread => ReferenceEquals(thread, claim.Thread));
        if (index < 0) return;
        try
        {
            if (store.TryUndoSidebarSettle(claim.Receipt, DateTimeOffset.UtcNow) is not { } restored) return;
            _threadUiStates[claim.Thread.ThreadId] = restored;
            ApplySidebarSnooze(claim.Thread.ThreadId, restored.SnoozedUntil);
            PublishSidebarThread(index, claim.Thread with { IsSettled = false, IsPinned = restored.IsPinned });
        }
        catch (DbException) { /* This one-shot notice cannot write over a stale claim. */ }
    }
    private static readonly TimeSpan SidebarUnpinLifetime = TimeSpan.FromSeconds(5);
    private sealed record SidebarUnpinClaim(ThreadRecord Thread, ProjectOption Project,
        SidebarUnpinUndoReceipt Receipt, string Token, long OfferedAt);
    private SidebarUnpinClaim? _sidebarUnpinClaim;
    private IDisposable? _sidebarUnpinExpiry;
    public string? SidebarUnpinUndoToken => _sidebarUnpinClaim?.Token;
    public bool HasSidebarUnpinUndo => _sidebarUnpinClaim is not null;
    public string SidebarUnpinNotice => UiText.T("已取消置顶");

    private void SetSidebarUnpinClaim(SidebarUnpinClaim? claim)
    {
        if (claim is not null && IsOrchestrationClosing) return;
        if (ReferenceEquals(_sidebarUnpinClaim, claim)) return;
        _sidebarUnpinExpiry?.Dispose();
        _sidebarUnpinExpiry = null;
        _sidebarUnpinClaim = claim;
        if (claim is not null) ScheduleSidebarUnpinExpiry(claim);
        OnPropertyChanged(nameof(SidebarUnpinUndoToken));
        OnPropertyChanged(nameof(HasSidebarUnpinUndo));
    }

    private void ScheduleSidebarUnpinExpiry(SidebarUnpinClaim claim)
    {
        // A replaced or consumed notice cannot be dismissed by its old callback.
        // Recheck monotonic elapsed time even if the dispatcher wakes slightly early.
        if (!ReferenceEquals(_sidebarUnpinClaim, claim)) return;
        var remaining = SidebarUnpinLifetime - Stopwatch.GetElapsedTime(claim.OfferedAt);
        if (remaining <= TimeSpan.Zero)
        {
            SetSidebarUnpinClaim(null);
            return;
        }
        _sidebarUnpinExpiry = DispatcherTimer.RunOnce(
            () => ScheduleSidebarUnpinExpiry(claim), remaining, DispatcherPriority.Background);
    }

    private bool TryHandleSidebarUnpin(int index, ThreadRecord thread)
    {
        if (PersistentEngine is not { } store || IsStaticPreview || IsImportedPreview || IsScheduledWorker ||
            IsOrchestrationClosing || !IsSidebarOpen || IsSearchingThreads || IsBatchSelection ||
            !CanOwnPassiveSettle(thread, out var project) || !thread.IsPinned || thread.IsSettled ||
            _threadUiStates.GetValueOrDefault(thread.ThreadId) is not
                { IsPinned: true, IsSettled: false, IsArchived: false, WorktreePath: null } expected ||
            expected.SnoozedUntil <= DateTimeOffset.UtcNow)
            return false;
        try
        {
            var receipt = expected.SnoozedUntil is null
                ? store.TryUnpinSidebarThreadWithUndo(thread, expected)
                : store.TryUnpinSnoozedSidebarThreadWithUndo(thread, expected);
            if (receipt is null) return true;
            var unpinned = thread with { IsPinned = false };
            _threadUiStates[thread.ThreadId] = receipt.Unpinned;
            PublishSidebarThread(index, unpinned);
            SetSidebarUnpinClaim(new(unpinned, project, receipt, Guid.NewGuid().ToString("N"), Stopwatch.GetTimestamp()));
        }
        catch (DbException) { /* A denied exact write is never retried without its ownership guard. */ }
        return true;
    }

    [RelayCommand]
    private void DismissSidebarUnpinUndo(string? token)
    {
        if (_sidebarUnpinClaim is { } claim && claim.Token == token) SetSidebarUnpinClaim(null);
    }

    [RelayCommand]
    private void UndoSidebarUnpin(string? token)
    {
        if (_sidebarUnpinClaim is not { } claim || claim.Token != token) return;
        SetSidebarUnpinClaim(null);
        // The UI timer is presentation, not the permission to restore;
        // an overdue callback is inert even before its timer can run.
        if (Stopwatch.GetElapsedTime(claim.OfferedAt) >= SidebarUnpinLifetime ||
            PersistentEngine is not { } store || IsOrchestrationClosing || !IsSidebarOpen || IsSearchingThreads ||
            IsBatchSelection || IsSettingsOpen || IsOverlayOpen ||
            !CanOwnPassiveSettle(claim.Thread, out var project) || !ReferenceEquals(project, claim.Project) ||
            _threadUiStates.GetValueOrDefault(claim.Thread.ThreadId) != claim.Receipt.Unpinned) return;
        var index = Threads.ToList().FindIndex(thread => ReferenceEquals(thread, claim.Thread));
        if (index < 0) return;
        try
        {
            var restored = claim.Receipt.Unpinned.SnoozedUntil is null
                ? store.TryUndoSidebarUnpin(claim.Receipt)
                : store.TryUndoSnoozedSidebarUnpin(claim.Receipt);
            if (restored is null) return;
            _threadUiStates[claim.Thread.ThreadId] = restored;
            PublishSidebarThread(index, claim.Thread with { IsPinned = true });
        }
        catch (DbException) { /* This one-shot notice cannot write over a stale claim. */ }
    }
}
