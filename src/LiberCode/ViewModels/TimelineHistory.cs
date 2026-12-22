using LiberCode.Contracts;
using LiberCode.Core.Orchestration;

namespace LiberCode.ViewModels;

public sealed partial class MainWindowViewModel
{
    private sealed record HistoryWindow(TimelineHistoryPaging.Cursor? First, TimelineHistoryPaging.Cursor? Last);
    private readonly Dictionary<string, HistoryWindow> _historyWindows = new(StringComparer.Ordinal);
    private int _historyStart;
    private int _historyEnd;

    internal bool HasEarlierHistory => !HasRetainedTimelineReplyHistory && _historyStart > 0;
    internal bool HasNewerHistory => !HasRetainedTimelineReplyHistory && _historyEnd < (ActiveThread?.Turns.Count ?? 0);

    private void ResetTimelineHistory(ThreadRecord? thread)
    {
        if (thread is null)
        {
            SetTimelineProjection(null, 0, 0);
            return;
        }
        var turns = thread.Turns;
        var end = turns.Count;
        var start = TimelineHistoryPaging.PageStart(turns, end, TimelineHistoryPaging.InitialUserTurns);
        if (_historyWindows.TryGetValue(thread.ThreadId, out var window))
        {
            if (window.First is { } first)
                start = TimelineHistoryPaging.Resolve(turns, first);
            if (window.Last is { } last)
            {
                // A detached window is identified by its old last row, not its
                // old numeric end. +1 only when that row actually survived.
                var position = TimelineHistoryPaging.Resolve(turns, last);
                end = Math.Clamp(position + (position < turns.Count && TimelineHistoryPaging.IsSameTurn(turns[position], last.Id) ? 1 : 0),
                    start, Math.Min(turns.Count, start + TimelineHistoryPaging.MaximumDetachedTurns));
                if (end == start && start < turns.Count) end++;
            }
        }

        if (start >= end && turns.Count > 0)
        {
            end = turns.Count;
            start = TimelineHistoryPaging.PageStart(turns, end, TimelineHistoryPaging.InitialUserTurns);
        }
        SetTimelineProjection(thread, start, end);
    }

    private void RefreshTimelineHistoryAfterRevision(ThreadRecord thread) => ResetTimelineHistory(thread);

    internal void RestoreLatestHistory()
    {
        if ((!HasNewerHistory && !HasRetainedTimelineReplyHistory) || ActiveThread is not { } thread) return;
        var turns = thread.Turns;
        SetTimelineProjection(thread,
            TimelineHistoryPaging.PageStart(turns, turns.Count, TimelineHistoryPaging.InitialUserTurns), turns.Count);
    }

    private void AppendActiveTimelineModel(ChatTurnViewModel model)
    {
        if (HasRetainedTimelineReplyHistory) RestoreLatestHistory();
        if (HasNewerHistory) return;
        // Preview publishes its record before constructing the live VM. Replace
        // that placeholder; never render the same durable ID twice.
        for (var i = ActiveTurns.Count - 1; i >= 0; i--)
        {
            if (ActiveTurns[i].Record.TurnId != model.Record.TurnId) continue;
            if (!ReferenceEquals(ActiveTurns[i], model))
            {
                model.ShowEarlierHistory = ActiveTurns[i].ShowEarlierHistory;
                ActiveTurns[i] = model;
            }
            return;
        }
        ActiveTurns.Add(model);
    }

    internal int LoadEarlierHistory(string? throughTurnId = null)
    {
        if (ActiveThread is not { } thread) return 0;
        var records = thread.Turns;
        if (throughTurnId is not null)
        {
            if (ActiveTurns.Any(turn => TimelineHistoryPaging.IsSameTurn(turn.Record, throughTurnId))) return 0;
            var target = TimelineHistoryPaging.Find(records, throughTurnId);
            if (target < 0) return 0;
            var (start, end) = TimelineHistoryPaging.Around(records, target);
            // If it fits in one adjacent page, preserve the existing rows and
            // visible anchor. Distant references get a bounded detached window.
            if (!HasRetainedTimelineReplyHistory && target < _historyStart && end >= _historyStart)
                return PrependHistory(thread, start);
            SetTimelineProjection(thread, start, end);
            return end - start;
        }

        return HasEarlierHistory
            ? PrependHistory(thread, TimelineHistoryPaging.PageStart(records, _historyStart, TimelineHistoryPaging.EarlierUserTurns))
            : 0;
    }

    internal int LoadNewerHistory(int firstVisibleIndex)
    {
        if (!HasNewerHistory || ActiveThread is not { } thread ||
            firstVisibleIndex < 0 || firstVisibleIndex >= ActiveTurns.Count)
            return 0;

        var end = TimelineHistoryPaging.PageEnd(thread.Turns, _historyEnd, TimelineHistoryPaging.EarlierUserTurns);
        var lastSafeStart = _historyStart + firstVisibleIndex;
        // A very tall visible row can leave the first visible index far from the
        // tail. In that case load a smaller page rather than evicting the anchor.
        end = Math.Min(end, lastSafeStart + TimelineHistoryPaging.MaximumDetachedTurns);
        var added = end - _historyEnd;
        if (added <= 0) return 0;

        var start = Math.Max(_historyStart, end - TimelineHistoryPaging.MaximumDetachedTurns);
        SetTimelineProjection(thread, start, end);
        return added;
    }

    private int PrependHistory(ThreadRecord thread, int start)
    {
        var previous = _historyStart;
        if (start >= previous) return 0;
        if (ActiveTurns.FirstOrDefault() is { } oldest) oldest.ShowEarlierHistory = false;
        var oldEnd = _historyEnd;
        var end = HasNewerHistory ? Math.Min(oldEnd, start + TimelineHistoryPaging.MaximumDetachedTurns) : oldEnd;
        RememberHistory(thread, start, end);
        for (var i = oldEnd; i > end; i--) ActiveTurns.RemoveAt(ActiveTurns.Count - 1);
        var superseded = ClaudeChecklistLifecycle.SupersededTurns(thread.Turns);
        for (var i = previous - 1; i >= start; i--)
        {
            var model = GetTurnModel(thread.Turns[i]);
            model.SetDurableChecklistReplacement(superseded.Contains(model.Record.TurnId));
            ActiveTurns.Insert(0, model);
        }
        UpdateEarlierHistoryButton();
        return previous - start;
    }

    private void SetTimelineProjection(ThreadRecord? thread, int start, int end)
    {
        ClearRetainedReplyHistory();
        var oldFirst = ActiveTurns.FirstOrDefault();
        RememberHistory(thread, start, end);
        var turns = thread?.Turns ?? [];
        var models = new ChatTurnViewModel[end - start];
        var superseded = ClaudeChecklistLifecycle.SupersededTurns(turns);
        for (var i = start; i < end; i++)
        {
            var model = GetTurnModel(turns[i]);
            model.SetDurableChecklistReplacement(superseded.Contains(model.Record.TurnId));
            models[i - start] = model;
        }
        if (oldFirst is not null && !ReferenceEquals(oldFirst, models.FirstOrDefault()))
            oldFirst.ShowEarlierHistory = false;
        var common = 0;
        while (common < ActiveTurns.Count && common < models.Length && ReferenceEquals(ActiveTurns[common], models[common]))
            common++;
        // On an ordinary live append, preserve existing scroll containers and
        // notify only the new tail; on a reanchor use one layout invalidation.
        if (common == ActiveTurns.Count)
        {
            for (var i = common; i < models.Length; i++) ActiveTurns.Add(models[i]);
        }
        else _activeTurns.ReplaceWith(models);
        UpdateEarlierHistoryButton();
    }

    private void RememberHistory(ThreadRecord? thread, int start, int end)
    {
        _historyStart = start;
        _historyEnd = end;
        if (thread is null || end <= start) return;
        var turns = thread.Turns;
        _historyWindows[thread.ThreadId] = new(TimelineHistoryPaging.Capture(turns, start),
            end < turns.Count ? TimelineHistoryPaging.Capture(turns, end - 1) : null);
    }

    private void UpdateEarlierHistoryButton()
    {
        if (ActiveTurns.FirstOrDefault() is { } first) first.ShowEarlierHistory = HasEarlierHistory;
    }

    private IEnumerable<(ChatTurnRecord Record, ChatTurnViewModel? Model)> EnumerateTimelineHistory()
    {
        var stored = ActiveThread?.Turns ?? [];
        var visible = new Dictionary<string, ChatTurnViewModel>(StringComparer.Ordinal);
        foreach (var turn in ActiveTurns) visible.TryAdd(turn.Record.TurnId, turn);
        foreach (var record in stored)
        {
            visible.Remove(record.TurnId, out var model);
            if (model is null && _turnModels.TryGetValue(record.TurnId, out var cached) && cached.IsLive)
                model = cached;
            yield return (record, model);
        }
        foreach (var model in visible.Values)
            yield return (model.Record, model);
    }
}
