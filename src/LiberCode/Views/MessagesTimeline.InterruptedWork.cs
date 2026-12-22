using System.ComponentModel;
using LiberCode.ViewModels;

namespace LiberCode.Views;

public partial class MessagesTimeline
{
    private ChatTurnViewModel? _interruptedWorkSuccessorTail;
    private long _interruptedWorkVisit = -1;
    private long _interruptedWorkDraftVisit = -1;
    private readonly Dictionary<ChatTurnViewModel, string> _observedWorkStarts = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<ChatTurnViewModel> _foldedInterruptedWork = new(ReferenceEqualityComparer.Instance);

    private void RefreshInterruptedWorkFolds()
    {
        var visit = _follow.Visit;
        if (!OwnsViewport(visit) || _workspace is not { OwnsLocalInterruptedWorkPresentation: true } workspace)
        {
            ClearInterruptedWorkFolds();
            return;
        }
        if (_interruptedWorkVisit != visit || _interruptedWorkDraftVisit != workspace.ComposerDraftVisit)
        {
            ClearInterruptedWorkFolds();
            _interruptedWorkVisit = visit;
            _interruptedWorkDraftVisit = workspace.ComposerDraftVisit;
        }

        var turns = workspace.ActiveTurns;
        var tail = turns.LastOrDefault();
        if (!ReferenceEquals(tail, _interruptedWorkSuccessorTail))
        {
            UnwatchInterruptedWorkSuccessorTail();
            _interruptedWorkSuccessorTail = tail;
            if (tail is not null) tail.PropertyChanged += InterruptedWorkSuccessorChanged;
        }

        var owned = new HashSet<ChatTurnViewModel>(turns, ReferenceEqualityComparer.Instance);
        foreach (var removed in _observedWorkStarts.Keys.Where(turn => !owned.Contains(turn)).ToArray())
            _observedWorkStarts.Remove(removed);

        // ActiveTurns are in transcript order. No wall-clock inference:
        // a queued/starting row alone is not evidence that the provider started.
        var successorIds = new HashSet<string>(StringComparer.Ordinal);
        var current = new HashSet<ChatTurnViewModel>(ReferenceEqualityComparer.Instance);
        for (var index = turns.Count - 1; index >= 0; index--)
        {
            var turn = turns[index];
            if (turn.InterruptedWorkRunId is { Length: > 0 } interruptedId &&
                successorIds.Count > (successorIds.Contains(interruptedId) ? 1 : 0))
                current.Add(turn);
            if (turn.StartedSuccessorRunId is { Length: > 0 } startId)
                _observedWorkStarts[turn] = startId;
            if (_observedWorkStarts.TryGetValue(turn, out var observedId))
                successorIds.Add(observedId);
        }

        foreach (var retired in _foldedInterruptedWork.Where(turn => !current.Contains(turn)).ToArray())
        {
            _foldedInterruptedWork.Remove(retired);
            retired.SetLaterStartedTurnForInterruptedWork(false);
        }
        foreach (var turn in current)
            if (_foldedInterruptedWork.Add(turn)) turn.SetLaterStartedTurnForInterruptedWork(true);
    }

    private void InterruptedWorkSuccessorChanged(object? sender, PropertyChangedEventArgs changed)
    {
        if (ReferenceEquals(sender, _interruptedWorkSuccessorTail) &&
            changed.PropertyName is nameof(ChatTurnViewModel.StartedSuccessorRunId) or nameof(ChatTurnViewModel.IsLive)
                or nameof(ChatTurnViewModel.Record) or null)
            RefreshInterruptedWorkFolds();
    }

    private void UnwatchInterruptedWorkSuccessorTail()
    {
        if (_interruptedWorkSuccessorTail is { } tail)
            tail.PropertyChanged -= InterruptedWorkSuccessorChanged;
        _interruptedWorkSuccessorTail = null;
    }

    private void ClearInterruptedWorkFolds()
    {
        UnwatchInterruptedWorkSuccessorTail();
        _interruptedWorkVisit = -1;
        _interruptedWorkDraftVisit = -1;
        _observedWorkStarts.Clear();
        var retired = _foldedInterruptedWork.ToArray();
        _foldedInterruptedWork.Clear();
        foreach (var turn in retired) turn.SetLaterStartedTurnForInterruptedWork(false);
    }
}
