namespace LiberCode.Core.Orchestration;

/// <summary>Preview metadata on a normal thread is not the same as opening a read-only snapshot window.</summary>
public static class ConversationSurfacePolicy
{
    public static bool CanWriteMain(bool importedPreview) => !importedPreview;

    public static bool CanReplyInSidePane(bool staticPreview, bool nativeProviderChild, string? activeThreadId,
        string? sideThreadId, bool activeThreadAvailable, bool sideThreadAvailable) =>
        !staticPreview && !nativeProviderChild && activeThreadAvailable && sideThreadAvailable &&
        !string.IsNullOrEmpty(activeThreadId) && !string.IsNullOrEmpty(sideThreadId) &&
        !string.Equals(activeThreadId, sideThreadId, StringComparison.Ordinal);

    public static bool CanUseLiveSideTurn(bool staticPreview, bool nativeProviderChild, bool sideThreadHasLiveRun,
        string? lastTurnId, string? liveTurnId) =>
        !staticPreview && !nativeProviderChild && sideThreadHasLiveRun &&
        !string.IsNullOrEmpty(lastTurnId) && string.Equals(lastTurnId, liveTurnId, StringComparison.Ordinal);
}
