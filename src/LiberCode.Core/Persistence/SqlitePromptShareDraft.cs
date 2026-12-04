using LiberCode.Core.Composer;

namespace LiberCode.Core.Persistence;

public sealed partial class SqliteOrchestrationEngine
{
    /// <summary>Applies an explicitly confirmed share as unsent text to an existing empty conversation.</summary>
    public PromptShareDraftStatus ApplyPromptShareDraft(PromptShareDraftReview review, PromptShareDraftChoice choice,
        PromptShareDraftSnapshot? current)
    {
        var plan = review.Plan(choice, current);
        if (plan is not { Status: PromptShareDraftStatus.Ready, Body: { } body }) return plan.Status;
        return TryInsertEmptyComposerDraftText(review.ThreadId, body)
            ? PromptShareDraftStatus.Applied : PromptShareDraftStatus.DestinationUnavailableOrOccupied;
    }
}
