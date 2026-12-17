using LiberCode.Contracts;

namespace LiberCode.Core.Orchestration;

public sealed record ComposerHistoryEntry(string TurnId, string Text);

public static class ComposerPromptHistory
{
    public static bool CanRecall(ChatTurnRecord turn) =>
        turn.Execution is not ({ IsAgentWake: true } or { SenderThreadId: not null } or { DeliveryRunId: not null }) &&
        !string.IsNullOrWhiteSpace(turn.UserMessage);

    // Records already contain the original composer body, not the provider
    // prompt expanded with reply excerpts, attachments or a system handoff.
    public static IEnumerable<ComposerHistoryEntry> NewestFirst(IReadOnlyList<ChatTurnRecord> turns)
    {
        string? previous = null;
        for (var i = turns.Count - 1; i >= 0; i--)
        {
            var turn = turns[i];
            if (!CanRecall(turn)) continue;
            var text = ComposerHistoryContext.WithoutDetachedChips(turn.UserMessage);
            if (string.IsNullOrWhiteSpace(text) || string.Equals(previous, text, StringComparison.Ordinal))
                continue;

            previous = text;
            yield return new(turn.TurnId, text);
        }
    }

    public static bool TryStep(IReadOnlyList<ChatTurnRecord> turns, ComposerHistoryEntry? position,
        bool backward, out ComposerHistoryEntry? next)
    {
        next = null;
        if (position is null && !backward) return false;
        ComposerHistoryEntry? newer = null;
        var found = position is null;
        foreach (var entry in NewestFirst(turns))
        {
            if (found)
            {
                next = entry;
                return true;
            }
            if (entry == position)
            {
                if (!backward)
                {
                    next = newer; // Past the newest entry: return to the empty editor.
                    return true;
                }
                found = true;
            }
            newer = entry;
        }
        // A rewind may remove the selected entry while the user is browsing.
        // Forward still lets them dismiss it, without guessing at its neighbor.
        return !backward && position is not null;
    }
}
