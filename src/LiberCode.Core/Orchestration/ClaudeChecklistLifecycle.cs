using LiberCode.Contracts;

namespace LiberCode.Core.Orchestration;

/// <summary>Validates causal checklist transitions without editing prior turns.</summary>
public static class ClaudeChecklistLifecycle
{
    public static ClaudeChecklistReplacement? Propose(IReadOnlyList<ChatTurnRecord> turns,
        ModelSelection selection, string scope, string session, ProviderTurnPlan newPlan)
    {
        if (!IsClaudeChecklist(newPlan) || selection.Driver != ProviderDriverKind.Claude ||
            string.IsNullOrEmpty(scope) || !ProviderSessionCheckpoint.IsNativeSessionId(session)) return null;
        for (var i = turns.Count - 1; i >= 0; i--)
        {
            var turn = turns[i];
            if (turn.IsInherited || !Matches(turn.Execution, selection, scope, session)) continue;
            var previous = turn.Activities.LastOrDefault(item => IsClaudeChecklist(item.Plan))?.Plan;
            if (previous is null) continue;
            return previous.ItemId == newPlan.ItemId ? null : new(turn.TurnId, previous.ItemId, newPlan.ItemId);
        }
        return null;
    }

    public static TurnExecutionInfo? ValidateForAppend(ThreadRecord existing, TurnExecutionInfo? execution,
        IReadOnlyList<TurnActivityItem>? activities)
    {
        if (execution is not { ClaudeChecklistReplaces: { } candidate }) return execution;
        if (execution is { SessionScope: { } scope, SessionId: { } session } &&
            Matches(execution, execution.Selection, scope, session) &&
            activities?.LastOrDefault(item => IsClaudeChecklist(item.Plan))?.Plan is { } current &&
            Propose(existing.Turns, execution.Selection, scope, session, current) == candidate)
            return execution;
        return execution with { ClaudeChecklistReplaces = null, ClaudeChecklistDetached = true };
    }

    public static IReadOnlySet<string> SupersededTurns(IReadOnlyList<ChatTurnRecord> turns)
    {
        var result = new HashSet<string>(StringComparer.Ordinal);
        // Most older threads have no causal edges. Build the lookup only when
        // they need one, and never honor a link to a later or inherited turn.
        if (!turns.Any(turn => turn.Execution?.ClaudeChecklistReplaces is not null)) return result;
        var earlier = new Dictionary<string, ChatTurnRecord>(StringComparer.Ordinal);
        foreach (var turn in turns)
        {
            if (!turn.IsInherited && turn.Execution is { ClaudeChecklistReplaces: { } transition,
                    SessionScope: { } scope, SessionId: { } session } current &&
                Matches(current, current.Selection, scope, session) &&
                earlier.TryGetValue(transition.ReplacedTurnId, out var from) &&
                Matches(from.Execution, current.Selection, scope, session) &&
                from.Activities.Any(item => item.Plan?.ItemId == transition.ReplacedPlanId && IsClaudeChecklist(item.Plan)) &&
                turn.Activities.Any(item => item.Plan?.ItemId == transition.NewPlanId && IsClaudeChecklist(item.Plan)))
                result.Add(transition.ReplacedTurnId);
            if (!turn.IsInherited) earlier.TryAdd(turn.TurnId, turn);
        }
        return result;
    }

    private static bool Matches(TurnExecutionInfo? execution, ModelSelection selection, string scope, string session) =>
        execution is { Selection.Driver: ProviderDriverKind.Claude, Status: ThreadStatus.Completed, ProviderCompletedAt: not null,
            IsAgentWake: false, Started: true, NativeSessionConfirmed: true, DeliveryRunId: null, SenderThreadId: null,
            ClaudeChecklistDetached: false,
            FreshContext: false, ApplicationRunId: { Length: > 0 } } &&
        execution.Selection.InstanceId == selection.InstanceId && execution.SessionScope == scope && execution.SessionId == session;

    private static bool IsClaudeChecklist(ProviderTurnPlan? plan) =>
        plan is { HasSteps: true } && plan.ItemId.StartsWith("claude-tasks-", StringComparison.Ordinal) &&
        Guid.TryParseExact(plan.ItemId.AsSpan("claude-tasks-".Length), "N", out var parsed) && parsed != Guid.Empty;
}
