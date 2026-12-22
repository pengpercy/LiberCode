using System.ComponentModel;
using Avalonia.Threading;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;

namespace LiberCode.Views;

public partial class MessagesTimeline
{
    private sealed record QueuedTimelineAnchor(MainWindowViewModel Workspace, long Visit, long DraftVisit,
        long Navigation, ChatTurnViewModel Turn, string RowKey, Guid QueueId);

    private QueuedTimelineAnchor? _queuedTimelineAnchor;

    private bool OwnsLocalQueuedTimeline() => _workspace?.OwnsLocalQueuedTimeline == true;

    private void ObservePendingQueuedTimelineTail(ChatTurnViewModel tail)
    {
        if (_workspace is not { } workspace || !OwnsViewport(_follow.Visit) || !OwnsLocalQueuedTimeline() ||
            _follow.Mode != TimelineFollowMode.FollowingEnd || workspace.IsThreadFindOpen ||
            tail.Record.Execution?.ComposerQueueId is not { } id || tail.LocalQueuedTimelineRunStarted != false) return;
        ClearQueuedTimelineAnchor();
        _queuedTimelineAnchor = new(workspace, _follow.Visit, workspace.ComposerDraftVisit,
            _lastUserNavigation, tail, RowKey(tail), id);
        tail.PropertyChanged += QueuedTimelineTailChanged;
    }

    private void QueuedTimelineTailChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (_queuedTimelineAnchor is not { } pending || !ReferenceEquals(sender, pending.Turn) ||
            args.PropertyName is not (nameof(ChatTurnViewModel.LocalQueuedTimelineRunStarted) or nameof(ChatTurnViewModel.IsLive))) return;
        var turn = pending.Turn;
        if (turn.IsLive && turn.LocalQueuedTimelineRunStarted == false &&
            turn.Record.Execution?.ComposerQueueId == pending.QueueId) return;
        ClearQueuedTimelineAnchor();
        if (!turn.IsLive || turn.LocalQueuedTimelineRunStarted != true) return;

        Dispatcher.UIThread.Post(() =>
        {
            if (!ReferenceEquals(_workspace, pending.Workspace) || !OwnsViewport(pending.Visit) ||
                pending.Workspace.ComposerDraftVisit != pending.DraftVisit || _lastUserNavigation != pending.Navigation ||
                !OwnsLocalQueuedTimeline() || pending.Workspace.IsThreadFindOpen ||
                !ReferenceEquals(pending.Workspace.ActiveTurns.LastOrDefault(), turn) ||
                turn is not { IsLive: true, HasMinimapPrompt: true, LocalQueuedTimelineRunStarted: true } ||
                turn.Record.Execution?.ComposerQueueId != pending.QueueId || RowKey(turn) != pending.RowKey) return;
            TryAnchorLiveTail(turn, pending.RowKey);
        }, DispatcherPriority.Render);
    }

    private void ClearQueuedTimelineAnchor()
    {
        if (_queuedTimelineAnchor is not { } pending) return;
        _queuedTimelineAnchor = null;
        pending.Turn.PropertyChanged -= QueuedTimelineTailChanged;
    }
}
