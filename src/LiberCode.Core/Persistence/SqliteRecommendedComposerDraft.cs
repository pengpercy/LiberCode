namespace LiberCode.Core.Persistence;

public sealed partial class SqliteOrchestrationEngine
{
    /// <summary>Inserts only unsent text after an explicit selection from a menu opened for this thread.</summary>
    public bool TryInsertRecommendedComposerDraft(string offeredThreadId, string? activeThreadId,
        string visibleDraftText, bool hasReply, bool hasAttachments, string localizedBody)
    {
        if (!string.Equals(offeredThreadId, activeThreadId, StringComparison.Ordinal) ||
            visibleDraftText.Length != 0 || hasReply || hasAttachments)
            return false;

        // This is a conditional insert, so a concurrent writer's draft also wins
        // when it hasn't been observed by the active composer yet.
        return TryInsertEmptyComposerDraftText(offeredThreadId, localizedBody);
    }
}
