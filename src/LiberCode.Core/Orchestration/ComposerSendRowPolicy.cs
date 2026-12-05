namespace LiberCode.Core.Orchestration;

/// <summary>Availability for the ordinary send or follow-up button, not provider question actions.</summary>
public static class ComposerSendRowPolicy
{
    public static bool HasContent(string? draft, int attachmentCount) =>
        !string.IsNullOrWhiteSpace(draft) || attachmentCount > 0;

    public static bool CanSubmit(string? draft, int attachmentCount, bool canWrite, bool providerQuestionPending,
        bool isStopping, bool routeEnabled) =>
        canWrite && !providerQuestionPending && !isStopping && routeEnabled && HasContent(draft, attachmentCount);
}
