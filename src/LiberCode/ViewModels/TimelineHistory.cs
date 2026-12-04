using LiberCode.Contracts;

namespace LiberCode.ViewModels;

public sealed partial class MainWindowViewModel
{
    private const int InitialHistoryUserTurns = 10;
    private const int EarlierHistoryUserTurns = 20;
    private const int MaxHistoryEntries = 75;
    private const int MaxTurnHistoryEntries = 500;
    private const int InlineActivityLimit = 150;
    private readonly Dictionary<string, int> _historyStarts = new(StringComparer.Ordinal);
    private int _historyStart;

    internal bool HasEarlierHistory => _historyStart > 0;

    private void ResetTimelineHistory(ThreadRecord? thread)
    {
        if (ActiveTurns.FirstOrDefault() is { } first) first.ShowEarlierHistory = false;
        var turns = thread?.Turns ?? [];
        _historyStart = thread is null ? 0 : Math.Clamp(_historyStarts.TryGetValue(thread.ThreadId, out var start)
            ? start : FindHistoryPageStart(turns, turns.Count, InitialHistoryUserTurns), 0, turns.Count);
        _activeTurns.ReplaceWith(turns.Skip(_historyStart).Select(GetTurnModel));
        UpdateEarlierHistoryButton();
    }

    internal int LoadEarlierHistory(string? throughTurnId = null)
    {
        if (!HasEarlierHistory || ActiveThread is not { } thread) return 0;
        var first = _historyStart;
        var records = thread.Turns;
        var start = FindHistoryPageStart(records, first, EarlierHistoryUserTurns);
        if (throughTurnId is not null)
        {
            var target = FindStoredTurnIndex(records, throughTurnId, first);
            if (target < 0) return 0;
            start = Math.Min(start, target);
        }

        if (ActiveTurns.FirstOrDefault() is { } oldest) oldest.ShowEarlierHistory = false;
        _historyStart = start;
        _historyStarts[thread.ThreadId] = start;
        if (throughTurnId is not null && first - start > EarlierHistoryUserTurns)
        {
            // Targeted navigation explicitly reanchors by turn ID. Avoid thousands
            // of collection notifications before the target can be brought into view.
            var expanded = records.Skip(start).Take(first - start).Select(GetTurnModel).Concat(ActiveTurns).ToArray();
            _activeTurns.ReplaceWith(expanded);
        }
        else
        {
            // Ordinary “load earlier” keeps the panel's existing anchor containers.
            for (var i = first - 1; i >= start; i--)
                ActiveTurns.Insert(0, GetTurnModel(records[i]));
        }
        UpdateEarlierHistoryButton();
        return first - start;
    }

    private void UpdateEarlierHistoryButton()
    {
        if (ActiveTurns.FirstOrDefault() is { } first) first.ShowEarlierHistory = HasEarlierHistory;
    }

    private static int FindStoredTurnIndex(IReadOnlyList<ChatTurnRecord> records, string turnId, int end)
    {
        for (var i = end - 1; i >= 0; i--)
            if (records[i].TurnId == turnId) return i;
        return -1;
    }

    private static int FindHistoryPageStart(IReadOnlyList<ChatTurnRecord> turns, int end, int userTurnLimit)
    {
        // LiberCode stores whole turns. Cap the initial projection without splitting a turn's tool log.
        var start = end;
        var userTurns = 0;
        var items = 0;
        var hasUserTurns = turns.Take(end).Any(IsUserHistoryTurn);
        var itemLimit = hasUserTurns ? MaxTurnHistoryEntries : MaxHistoryEntries;
        while (start > 0 && userTurns < userTurnLimit && end - start < MaxHistoryEntries)
        {
            var turn = turns[start - 1];
            var count = 1 + Math.Min(turn.Activities.Count, InlineActivityLimit);
            if (start < end && items + count > itemLimit) break;
            items += count;
            if (IsUserHistoryTurn(turn)) userTurns++;
            start--;
        }
        return start;
    }

    private static bool IsUserHistoryTurn(ChatTurnRecord record) =>
        record.Execution is not { IsAgentWake: true } && record.Execution?.SenderThreadId is null &&
        (!string.IsNullOrWhiteSpace(record.UserMessage) || record.Attachments is { Count: > 0 });
}
