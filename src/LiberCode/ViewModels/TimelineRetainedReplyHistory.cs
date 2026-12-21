using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using ReplyWindows = LiberCode.Core.Orchestration.TimelineRetainedWindows;

namespace LiberCode.ViewModels;

public sealed partial class MainWindowViewModel
{
    private sealed record RetainedReplyHistory(ThreadRecord Owner, long Visit, ReplyWindows.Plan Plan);
    private sealed record RetainedReplyGap(RetainedReplyHistory Window, ReplyWindows.Span Span);
    private RetainedReplyHistory? _retainedReplyHistory;

    internal bool HasRetainedTimelineReplyHistory => _retainedReplyHistory is not null;

    private bool OwnsRetainedReplyHistory(ThreadRecord owner, long visit) =>
        !IsStaticPreview && !IsOrchestrationClosing && PersistentEngine is not null &&
        ActiveThread is { } active && active.ThreadId == owner.ThreadId &&
        ReferenceEquals(active.Turns, owner.Turns) && ComposerDraftVisit == visit &&
        owner.ImportedConversation is null && !_archivedThreads.Contains(owner.ThreadId) &&
        CurrentProject is { IsRemote: false, IsArchived: false } project && project.Id == owner.ProjectId &&
        !IsThreadFindOpen && !IsActiveThreadRunning && !_liveRuns.ContainsKey(owner.ThreadId) &&
        !ActiveTurns.Any(model => model.IsLive);

    private bool TryRetainReplySourceHistory(string turnId, Action beforeProjection)
    {
        if (ActiveThread is not { } thread || !OwnsRetainedReplyHistory(thread, ComposerDraftVisit)) return false;
        var turns = thread.Turns;
        var visit = ComposerDraftVisit;
        var target = -1;
        for (var i = 0; i < turns.Count; i++)
        {
            if (!string.Equals(turns[i].TurnId, turnId, StringComparison.Ordinal)) continue;
            if (target >= 0) return false;
            target = i;
        }
        if (target < 0 || ActiveTurns.Count == 0 || _historyStart >= _historyEnd || _historyEnd > turns.Count)
            return false;

        var prior = _retainedReplyHistory;
        if (prior is not null && (prior.Owner.ThreadId != thread.ThreadId || prior.Visit != visit || !prior.Plan.IsFor(turns)))
            return false;

        IReadOnlyList<ReplyWindows.Span> existing = prior?.Plan.Windows ?? [new(_historyStart, _historyEnd)];
        // Adjacent ordinary citation jumps keep their established behavior. When
        // a session already has detached regions an adjacent target may fill one edge.
        var (start, end) = TimelineHistoryPaging.Around(turns, target);
        if (prior is null && start <= _historyEnd && end >= _historyStart) return false;
        var requests = existing.Select(window =>
                new ReplyWindows.Request(window, new(window.Start, turns[window.Start].TurnId)))
            .Append(new ReplyWindows.Request(new(start, end), new(target, turns[target].TurnId))).ToArray();
        if (!ReplyWindows.TryCreate(turns, requests, new(150, 500), out var next) || next is null) return false;
        beforeProjection();
        return OwnsRetainedReplyHistory(thread, visit) && ReferenceEquals(_retainedReplyHistory, prior) &&
            ApplyRetainedReplyHistory(thread, visit, existing, next);
    }

    internal bool TryLoadSkippedTurns(ChatTurnViewModel boundary, object receipt)
    {
        if (receipt is not RetainedReplyGap gap || !ReferenceEquals(boundary.SkippedHistoryBefore, gap) ||
            !ReferenceEquals(gap.Window, _retainedReplyHistory) || !ActiveTurns.Contains(boundary) ||
            !OwnsRetainedReplyHistory(gap.Window.Owner, gap.Window.Visit) ||
            !gap.Window.Plan.TryFill(gap.Window.Owner.Turns, gap.Span, ReplyWindows.GapEdge.Later, out var next) || next is null)
            return false;

        return ApplyRetainedReplyHistory(gap.Window.Owner, gap.Window.Visit, gap.Window.Plan.Windows, next);
    }

    private bool ApplyRetainedReplyHistory(ThreadRecord thread, long visit, IReadOnlyList<ReplyWindows.Span> existing, ReplyWindows.Plan next)
    {
        var stored = thread.Turns;
        if (!next.IsFor(stored) || existing.Sum(span => span.Length) != ActiveTurns.Count) return false;
        var original = new Dictionary<int, ChatTurnViewModel>();
        var nextShown = 0;
        foreach (var span in existing)
            for (var ordinal = span.Start; ordinal < span.End; ordinal++)
            {
                var model = ActiveTurns[nextShown++];
                if (model.Record.TurnId != stored[ordinal].TurnId || !next.Windows.Any(window => window.Contains(ordinal)))
                    return false;
                original.Add(ordinal, model);
            }

        var actualIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var window in next.Windows)
            for (var i = window.Start; i < window.End; i++)
                if (!actualIds.Add(stored[i].TurnId))
                    return false;
        var superseded = ClaudeChecklistLifecycle.SupersededTurns(stored);
        var desired = new List<ChatTurnViewModel>();
        foreach (var span in next.Windows)
            for (var ordinal = span.Start; ordinal < span.End; ordinal++)
            {
                if (original.TryGetValue(ordinal, out var shown)) { desired.Add(shown); continue; }
                var model = GetTurnModel(stored[ordinal]);
                model.SetDurableChecklistReplacement(superseded.Contains(model.Record.TurnId));
                desired.Add(model);
            }

        // Enter detached-reading before collection changes can invoke viewport follow.
        var frame = new RetainedReplyHistory(thread, visit, next);
        var gapsByOrdinal = next.Gaps.ToDictionary(gap => gap.End, gap => new RetainedReplyGap(frame, gap));
        _retainedReplyHistory = frame;
        var position = 0;
        foreach (var window in next.Windows)
            for (var i = window.Start; i < window.End; i++)
            {
                var model = desired[position++];
                model.ShowEarlierHistory = false;
                model.SkippedHistoryBefore = gapsByOrdinal.GetValueOrDefault(i);
            }
        // Never replace the existing VM/container merely because surrounding history was loaded.
        for (var i = 0; i < desired.Count; i++)
            if (i >= ActiveTurns.Count || !ReferenceEquals(ActiveTurns[i], desired[i]))
                ActiveTurns.Insert(i, desired[i]);

        if (next.Gaps.Count == 0)
        {
            var merged = next.Windows.Single();
            _retainedReplyHistory = null;
            RememberHistory(thread, merged.Start, merged.End);
            UpdateEarlierHistoryButton();
        }
        return true;
    }

    private void ClearRetainedReplyHistory()
    {
        if (_retainedReplyHistory is null) return;
        _retainedReplyHistory = null;
        foreach (var model in ActiveTurns) model.SkippedHistoryBefore = null;
    }
}
