using LiberCode.Contracts;

namespace LiberCode.Core.Orchestration;

public enum ConversationHandoffState { Pending, InProgress, Completed, Failed }

public sealed record ConversationHandoffPresentation(ModelSelection From, ModelSelection To, ConversationHandoffState State);

/// <summary>Presentation only: a draft never grants access to a provider session or initiates a transfer.</summary>
public static class ConversationContextHandoff
{
    public static ConversationHandoffPresentation? Pending(IReadOnlyList<ChatTurnRecord> history,
        ModelSelection? target, bool targetUsable, string? confirmedContinuationScope = null,
        TurnExecutionInfo? liveExecution = null)
    {
        if (!targetUsable || target is null || string.IsNullOrWhiteSpace(target.InstanceId) ||
            string.IsNullOrWhiteSpace(target.ModelId)) return null;

        // Only a recorded, started handoff supplies a destination before the turn is persisted.
        // Preparatory intent alone does not prevent showing the draft preview.
        var source = Committed(liveExecution)?.State == ConversationHandoffState.InProgress ? liveExecution : null;
        // Rewind removes rows from the committed history; local-only placeholders never become the source.
        for (var i = history.Count - 1; source is null && i >= 0; i--)
        {
            if (history[i].Execution is { Started: true } executed && HasValidSelection(executed.Selection))
                source = executed;
        }

        if (source is null || SameInstance(source.Selection, target)) return null;
        if (source.Selection.Driver == target.Driver && !string.IsNullOrWhiteSpace(confirmedContinuationScope) &&
            string.Equals(source.ContinuationScope, confirmedContinuationScope, StringComparison.Ordinal)) return null;

        return new(source.Selection, target, ConversationHandoffState.Pending);
    }

    public static ConversationHandoffPresentation? Committed(TurnExecutionInfo? execution)
    {
        if (execution is not { Started: true, FreshContext: false, ContextTransferAttached: true,
                PreviousSelection: { } previous } actual ||
            string.IsNullOrWhiteSpace(actual.Handoff) || SameInstance(previous, actual.Selection) ||
            actual.SharedContinuation || !HasValidSelection(previous) || !HasValidSelection(actual.Selection)) return null;

        var state = actual.Status switch
        {
            ThreadStatus.Preparing or ThreadStatus.Starting or ThreadStatus.Running or ThreadStatus.Waiting =>
                ConversationHandoffState.InProgress,
            ThreadStatus.Completed when actual.ProviderCompletedAt is not null => ConversationHandoffState.Completed,
            ThreadStatus.Failed or ThreadStatus.Cancelled or ThreadStatus.Interrupted => ConversationHandoffState.Failed,
            _ => (ConversationHandoffState?)null
        };
        return state is { } visible ? new(previous, actual.Selection, visible) : null;
    }

    private static bool SameInstance(ModelSelection left, ModelSelection right) => left.Driver == right.Driver &&
        string.Equals(left.InstanceId, right.InstanceId, StringComparison.Ordinal);

    private static bool HasValidSelection(ModelSelection selection) =>
        !string.IsNullOrWhiteSpace(selection.InstanceId) && !string.IsNullOrWhiteSpace(selection.ModelId);
}
