using System.Data.Common;
using LiberCode.Contracts;

namespace LiberCode.ViewModels;

public sealed partial class MainWindowViewModel
{
    private long _sidebarParkForegroundVisit;
    private sealed record SidebarParkIntent(string TargetId);
    private SidebarParkIntent? _pendingSidebarPark;

    // Only explicit, single-row actions may advance. Choose from the original
    // visible order before settling moves the source to the lower shelf.
    internal async Task ParkSidebarThreadAsync(ThreadRecord source, DateTimeOffset? snoozeUntil = null,
        Func<bool>? tryCommitSnooze = null)
    {
        var foreground = _sidebarParkForegroundVisit;
        var visit = ComposerDraftVisit;
        var selection = _threadSelectionRequest;
        var index = RecentThreads.ToList().FindIndex(row => ReferenceEquals(row.Thread, source));
        var target = index >= 0 && OwnsForeground() && !source.IsSettled && !IsSnoozed(source) &&
            IsIdleRoot(source) && !RecentThreads[index].IsRunning
            ? RecentThreads.Skip(index + 1).Concat(RecentThreads.Take(index).Reverse())
                .FirstOrDefault(Eligible)?.Thread : null;

        // Preserve the original write and project actions, including for
        // background rows; a rejected or redundant write grants no selection.
        var changed = snoozeUntil is null ? (TryPassiveSidebarSettleWithUndo(source) ?? TrySetSettled(source, true)) :
            tryCommitSnooze?.Invoke() ?? TrySnooze(source, snoozeUntil);
        if (!changed || target is null || selection != _threadSelectionRequest || !OwnsForeground() ||
            PersistentEngine is not { } store || _threadUiStates.GetValueOrDefault(source.ThreadId) is not { } state ||
            ActiveThread is not { } parked || parked != (snoozeUntil is null
                ? source with { IsSettled = true, IsPinned = false } : source)) return;

        // Re-marking the same unread destination or editing the original
        // prompt supersedes this request, even if the visible values revert.
        var intent = new SidebarParkIntent(target.ThreadId);
        _pendingSidebarPark = intent;
        try { await SelectWorkspaceDestinationAfterDraftAsync(() => false, Advance); }
        finally
        {
            if (ReferenceEquals(_pendingSidebarPark, intent)) _pendingSidebarPark = null;
        }

        bool Advance()
        {
            // A delayed editor write must not move a later visit, consume an
            // unread marker in the background or retarget a replacement row.
            if (!ReferenceEquals(_pendingSidebarPark, intent) || !OwnsForeground() ||
                !ReferenceEquals(ActiveThread, parked) || !IsIdleRoot(parked) ||
                _threadUiStates.GetValueOrDefault(source.ThreadId) != state ||
                (snoozeUntil is null ? !state.IsSettled : state.SnoozedUntil != snoozeUntil || !IsSnoozed(parked)) ||
                !RecentThreads.Any(row => ReferenceEquals(row.Thread, target) && Eligible(row))) return false;
            try
            {
                if (!store.CanNavigateAfterSidebarPark(parked, state, target)) return false;
            }
            catch (DbException) { return false; }

            SelectThread(target, fromSidebar: true);
            RememberLocalStartProject(CurrentProject);
            return true;
        }

        bool OwnsForeground() => _conversationWindowActive == true && foreground == _sidebarParkForegroundVisit &&
            visit == ComposerDraftVisit && !IsOrchestrationClosing && !IsStaticPreview && !IsScheduledWorker &&
            ActiveThread is { } current && current.ThreadId == source.ThreadId && current.ProjectId == source.ProjectId &&
            IsSidebarOpen && !IsSearchingThreads && !IsBatchSelection && !IsSettingsOpen && !IsOverlayOpen &&
            !IsRightPanelMaximized && !IsModelPickerOpen && !HasProviderQuestion && !HasPendingPreviewAction;

        bool Eligible(ThreadRow row) => row.Thread.ThreadId != source.ThreadId && !row.IsRunning &&
            !row.Thread.IsSettled && !IsSnoozed(row.Thread) && IsIdleRoot(row.Thread);

        bool IsIdleRoot(ThreadRecord thread) => thread.ProjectId == source.ProjectId &&
            thread.LocalSideChatParentId is null && thread.ImportedConversation is null &&
            Threads.Any(t => ReferenceEquals(t, thread)) && IsSidebarRootThread(thread) && IsAvailableLocalThread(thread) &&
            !IsRunning(thread) && ComposerStopOwner(thread.ThreadId) is null &&
            !_settlementLabels.ContainsKey(thread.ThreadId) && !_pendingActions.ContainsKey(thread.ThreadId) &&
            !_providerQuestions.ContainsKey(thread.ThreadId) && !_delegations.ListByParent(thread.ThreadId).Any(t => t.IsActive);
    }
}
