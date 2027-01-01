using LiberCode.Contracts;

namespace LiberCode.Core.Orchestration;

internal static class ThreadFork
{
    internal static ThreadRecord Create(ThreadRecord source, string? turnId, string title)
    {
        var target = turnId is null ? source.Turns.LastOrDefault() : source.Turns.FirstOrDefault(turn => turn.TurnId == turnId);
        if (turnId is not null && (target is null || target.Execution is { Status: not ThreadStatus.Completed } ||
            string.IsNullOrWhiteSpace(target.WorkLog?.FinalMarkdown ?? target.AssistantMarkdown)))
            throw new InvalidOperationException("The selected response is unavailable for forking.");

        var forkId = $"thread:{Guid.NewGuid():N}";
        var inherited = new List<ChatTurnRecord>();
        var knownTurnIds = source.Turns.GroupBy(turn => turn.TurnId, StringComparer.Ordinal)
            .Where(group => group.Count() == 1).Select(group => group.Key).ToHashSet(StringComparer.Ordinal);
        var copiedTurnIds = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var turn in source.Turns)
        {
            // Inherit the conversation, never the provider session or a mailbox delivery from the source.
            var copiedId = $"turn:{Guid.NewGuid():N}";
            var reply = turn.ReplyTo;
            // Copy only the identity of an already inherited local assistant
            // source. Foreign or unavailable receipts stay inert in the fork.
            if (reply is { ActivityId: null } && reply.ThreadId == source.ThreadId &&
                copiedTurnIds.TryGetValue(reply.TurnId, out var copiedSourceId))
                reply = reply with { ThreadId = forkId, TurnId = copiedSourceId };
            inherited.Add(turn with
            {
                TurnId = copiedId,
                IsInherited = true,
                ReplyTo = reply,
                Execution = turn.Execution is { } execution ? execution with
                {
                    ScheduledPrompt = null,
                    ClaudeChecklistReplaces = null,
                    SessionId = null, SessionScope = null, NativeSessionConfirmed = false, DeliveryRunId = null, DeliveredTaskIds = null, GitCheckpoint = null, ClaudeContext = null, ClaudeContextCompaction = null, CodexAsyncQuestions = null, CodexUserStoppedNativeTurnId = null
                } : null
            });
            if (knownTurnIds.Contains(turn.TurnId)) copiedTurnIds.Add(turn.TurnId, copiedId);
            if (turn.TurnId == target?.TurnId) break;
        }
        var selection = target?.Execution?.Selection ?? source.Selection;
        return source with
        {
            ThreadId = forkId, Title = title, Status = ThreadStatus.Idle, UpdatedRelative = "刚刚",
            LastActivityAt = DateTimeOffset.UtcNow, LocalSideChatParentId = null,
            Selection = selection, IsPinned = false, IsSettled = false,
            ParticipatingDrivers = inherited.Select(turn => turn.Execution?.Selection.Driver ??
                (Enum.TryParse<ProviderDriverKind>(turn.ProviderLabel, out var kind) ? kind : selection.Driver))
                .Append(selection.Driver).Distinct().ToArray(),
            Turns = inherited, ForkedFrom = target is null ? null : new(source.ThreadId, target.TurnId)
        };
    }
}
