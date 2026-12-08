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

        var inherited = new List<ChatTurnRecord>();
        foreach (var turn in source.Turns)
        {
            // Inherit the conversation, never the provider session or a mailbox delivery from the source.
            inherited.Add(turn with
            {
                TurnId = $"turn:{Guid.NewGuid():N}",
                Execution = turn.Execution is { } execution ? execution with
                {
                    SessionId = null, SessionScope = null, NativeSessionConfirmed = false, DeliveryRunId = null, DeliveredTaskIds = null, GitCheckpoint = null
                } : null
            });
            if (turn.TurnId == target?.TurnId) break;
        }
        var selection = target?.Execution?.Selection ?? source.Selection;
        return source with
        {
            ThreadId = $"thread:{Guid.NewGuid():N}", Title = title, Status = ThreadStatus.Idle, UpdatedRelative = "刚刚",
            LastActivityAt = DateTimeOffset.UtcNow,
            Selection = selection, IsPinned = false, IsSettled = false,
            ParticipatingDrivers = inherited.Select(turn => turn.Execution?.Selection.Driver ??
                (Enum.TryParse<ProviderDriverKind>(turn.ProviderLabel, out var kind) ? kind : selection.Driver))
                .Append(selection.Driver).Distinct().ToArray(),
            Turns = inherited, ForkedFrom = target is null ? null : new(source.ThreadId, target.TurnId)
        };
    }
}
