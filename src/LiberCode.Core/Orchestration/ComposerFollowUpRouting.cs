using LiberCode.Contracts;

namespace LiberCode.Core.Orchestration;

/// <summary>Scope captured when an ordinary local provider stream starts.</summary>
public sealed record ComposerRunningTurn(
    ModelSelection Selection, RuntimeMode RuntimeMode, InteractionMode InteractionMode);

/// <summary>Conservative gate for the existing cancel-and-restart fallback, not native steering.</summary>
public static class ComposerFollowUpRouting
{
    public static bool CanRestart(
        ComposerRunningTurn? activeTurn,
        ModelSelection selection,
        RuntimeMode? runtimeCeiling,
        InteractionMode? interactionCeiling,
        bool canSteer,
        bool runCancelled,
        bool hasPendingApproval,
        bool isMultiModel,
        bool hasActiveChildren,
        bool plainText)
    {
        // Only these local drivers have a known continuation path. A mismatch
        // must leave the original run alive and route the message to the queue.
        return activeTurn is not null && canSteer && !runCancelled && !hasPendingApproval &&
            !isMultiModel && !hasActiveChildren && plainText &&
            selection.Driver is ProviderDriverKind.Codex or ProviderDriverKind.Claude &&
            activeTurn.Selection == selection && activeTurn.RuntimeMode == runtimeCeiling &&
            activeTurn.InteractionMode == interactionCeiling;
    }
}
