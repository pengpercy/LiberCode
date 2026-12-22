using LiberCode.Contracts;

namespace LiberCode.Core.Orchestration;

/// <summary>Computes turn windows without materializing presentation models.</summary>
public static class TimelineHistoryPaging
{
    public const int InitialUserTurns = 10;
    public const int EarlierUserTurns = 20;
    public const int MaximumPageTurns = 75;
    public const int MaximumDetachedTurns = 2 * MaximumPageTurns;
    internal const int MaximumPageItems = 500;
    internal const int InlineActivityLimit = 150;

    public readonly record struct Cursor(int Position, string Id, string? PreviousId, string? NextId);

    public static Cursor? Capture(IReadOnlyList<ChatTurnRecord> turns, int position) =>
        position >= 0 && position < turns.Count
            ? new(position, turns[position].TurnId, position == 0 ? null : turns[position - 1].TurnId,
                position + 1 == turns.Count ? null : turns[position + 1].TurnId)
            : null;

    public static int Resolve(IReadOnlyList<ChatTurnRecord> turns, Cursor cursor)
    {
        if (cursor.Position >= 0 && cursor.Position < turns.Count && turns[cursor.Position].TurnId == cursor.Id)
            return cursor.Position;
        // A transient application-run alias is a fallback. It cannot
        // outrank an exact durable turn, even at the original position.
        var exact = IndexOf(turns, cursor.Id, preferredAliasPosition: cursor.Position);
        if (exact >= 0) return exact;
        // Once the anchor has disappeared, prefer its surviving left boundary so
        // that turns inserted where it used to be remain reachable.
        var previous = IndexOf(turns, cursor.PreviousId);
        if (previous >= 0) return previous + 1;
        var next = IndexOf(turns, cursor.NextId);
        return next >= 0 ? next : Math.Clamp(cursor.Position, 0, turns.Count);
    }

    public static int Find(IReadOnlyList<ChatTurnRecord> turns, string id) => IndexOf(turns, id);

    public static bool IsSameTurn(ChatTurnRecord turn, string id) =>
        turn.TurnId == id || turn.Execution?.ApplicationRunId == id;

    private static int IndexOf(IReadOnlyList<ChatTurnRecord> turns, string? id, int preferredAliasPosition = -1)
    {
        if (id is null) return -1;
        var settledAlias = -1;
        for (var i = turns.Count - 1; i >= 0; i--)
        {
            if (turns[i].TurnId == id) return i;
            if ((settledAlias < 0 || i == preferredAliasPosition) && turns[i].Execution?.ApplicationRunId == id)
                settledAlias = i;
        }
        return settledAlias;
    }

    public static int PageStart(IReadOnlyList<ChatTurnRecord> turns, int end, int userLimit)
    {
        end = Math.Clamp(end, 0, turns.Count);
        var start = end;
        var userTurns = 0;
        var items = 0;
        while (start > 0 && userTurns < userLimit && end - start < MaximumPageTurns)
        {
            var turn = turns[start - 1];
            var count = 1 + Math.Min(turn.Activities.Count, InlineActivityLimit);
            // A single complete turn always fits; never split its activity log.
            if (start < end && items + count > MaximumPageItems) break;
            items += count;
            if (turn.Execution is not { IsAgentWake: true } && turn.Execution?.SenderThreadId is null &&
                (!string.IsNullOrWhiteSpace(turn.UserMessage) || turn.Attachments is { Count: > 0 }))
                userTurns++;
            start--;
        }
        return start;
    }

    public static int PageEnd(IReadOnlyList<ChatTurnRecord> turns, int start, int userLimit)
    {
        start = Math.Clamp(start, 0, turns.Count);
        var end = start;
        var userTurns = 0;
        var items = 0;
        while (end < turns.Count && userTurns < userLimit && end - start < MaximumPageTurns)
        {
            var turn = turns[end];
            var count = 1 + Math.Min(turn.Activities.Count, InlineActivityLimit);
            if (end > start && items + count > MaximumPageItems) break;
            items += count;
            if (turn.Execution is not { IsAgentWake: true } && turn.Execution?.SenderThreadId is null &&
                (!string.IsNullOrWhiteSpace(turn.UserMessage) || turn.Attachments is { Count: > 0 }))
                userTurns++;
            end++;
        }
        return end;
    }

    // A distant exact hit needs its context, not every turn between it and the tail.
    public static (int Start, int End) Around(IReadOnlyList<ChatTurnRecord> turns, int position)
    {
        if (position < 0 || position >= turns.Count)
            throw new ArgumentOutOfRangeException(nameof(position));
        var start = PageStart(turns, position + 1, InitialUserTurns);
        var end = Math.Min(turns.Count, position + 1 + InitialUserTurns);
        return (start, end);
    }
}
