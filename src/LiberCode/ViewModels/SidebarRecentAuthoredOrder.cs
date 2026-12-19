using LiberCode.Contracts;

namespace LiberCode.ViewModels;

public sealed partial class MainWindowViewModel
{
    private const int MaximumRecentAuthorshipTurns = 256;

    private void OrderLocalRecentByAuthoredInput(List<ThreadRow> rows)
    {
        var stamped = new List<(int Slot, ThreadRow Row, DateTimeOffset AuthoredAt)>();
        for (var index = 0; index < rows.Count; index++)
        {
            var row = rows[index];
            var thread = row.Thread;
            if (row.Project.IsRemote || row.HasPendingTitleInput || row.IsRunning || row.SnoozedUntil is not null ||
                thread.IsPinned || thread.IsSettled || thread.ImportedConversation is not null ||
                thread.LocalSideChatParentId is not null || thread.IsBorrowedWorktree || thread.ForkedFrom is not null ||
                _threadUiStates.GetValueOrDefault(thread.ThreadId)?.SortIndex is not null ||
                LatestConfirmedAuthoredInput(thread.Turns) is not { } authoredAt)
                continue;
            stamped.Add((index, row, authoredAt));
        }
        if (stamped.Count < 2) return;

        // Preserve the original slots of anything manually ranked, remote,
        // snoozed, or lacking authoritative provenance. Equal author times
        // retain the incoming stable ordering.
        var next = stamped.OrderByDescending(item => item.AuthoredAt).GetEnumerator();
        using (next)
            foreach (var item in stamped)
            {
                if (!next.MoveNext()) break;
                rows[item.Slot] = next.Current.Row;
            }
    }

    internal static DateTimeOffset? LatestConfirmedAuthoredInput(IReadOnlyList<ChatTurnRecord> turns)
    {
        if (turns.Count > MaximumRecentAuthorshipTurns) return null;
        DateTimeOffset? latest = null;
        foreach (var turn in turns)
        {
            var execution = turn.Execution;
            if (turn.IsInherited) return null;
            if (execution is ({ IsAgentWake: true } or { SenderThreadId: not null } or { DeliveryRunId: not null }
                or { ScheduledPrompt: not null } or { UsageLimitRecoveryOf: not null }))
                continue;
            // Steers lack uniform authored provenance. Keep this row in its
            // existing order rather than misclassifying a forwarded prompt.
            if (execution?.NativeSteerMessages is { Count: > 0 }) return null;
            if (string.IsNullOrWhiteSpace(turn.UserMessage) && turn.Attachments is not { Count: > 0 })
                continue;
            // The display Timestamp is only a local clock label; it is not
            // used for legacy rows lacking an exact persisted author instant.
            if (execution?.UserMessageAt is not { } authoredAt || authoredAt == default) return null;
            if (latest is null || authoredAt > latest.Value) latest = authoredAt;
        }
        return latest;
    }
}
