using LiberCode.Contracts;

namespace LiberCode.Core.Orchestration;

public sealed record ComposerHistoryEntry(string TurnId, string Text);

public static class ComposerPromptHistory
{
    public static bool CanRecall(ChatTurnRecord turn) =>
        turn.Execution is not ({ IsAgentWake: true } or { SenderThreadId: not null } or
            { DeliveryRunId: not null } or { ScheduledPrompt: not null }) &&
        !string.IsNullOrWhiteSpace(turn.UserMessage) &&
        !IsLegacyScheduledRecord(turn.TurnId, turn.UserMessage);

    private static bool IsLegacyScheduledRecord(string turnId, string body)
    {
        const string idPrefix = "scheduled-task-message:";
        const string bodyPrefix = "[Triggered by schedule task: ";
        // A line that a person merely typed isn't provenance. Legacy rows
        // must also carry the exact stored automation ID format.
        if (string.IsNullOrEmpty(turnId) || !turnId.StartsWith(idPrefix, StringComparison.Ordinal) ||
            !body.StartsWith(bodyPrefix, StringComparison.Ordinal)) return false;
        var id = turnId.AsSpan(idPrefix.Length);
        var statusStart = id.LastIndexOf(':');
        if (statusStart <= 0 ||
            (!id[(statusStart + 1)..].SequenceEqual("scheduled") && !id[(statusStart + 1)..].SequenceEqual("manual")))
            return false;
        var stampStart = id[..statusStart].LastIndexOf(':');
        if (stampStart <= 0 || stampStart + 1 == statusStart) return false;
        foreach (var ch in id[..stampStart])
            if (ch is '\r' or '\n' or '\u2028' or '\u2029') return false;
        foreach (var digit in id[(stampStart + 1)..statusStart])
            if (!char.IsAsciiDigit(digit)) return false;

        var header = body.AsSpan();
        var lineEnd = header.IndexOfAny('\r', '\n');
        if (lineEnd <= bodyPrefix.Length + 1 || header[lineEnd - 1] != ']') return false;
        var separator = header[lineEnd..];
        if (separator[0] == '\r') separator = separator[1..];
        if (separator.IsEmpty || separator[0] != '\n') return false;
        separator = separator[1..];
        if (!separator.IsEmpty && separator[0] == '\r') separator = separator[1..];
        return !separator.IsEmpty && separator[0] == '\n';
    }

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
