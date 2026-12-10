using LiberCode.Contracts;

namespace LiberCode.Core.Orchestration;

/// <summary>Compares the visible draft only; preparation results are not draft content.</summary>
public static class ComposerDraftOwnership
{
    public static bool IsUnchanged<TAttachment>(
        string? originalContext, string? currentContext, long originalVisit, long currentVisit,
        string originalText, string currentText, TurnReplyReference? originalReply, TurnReplyReference? currentReply,
        IReadOnlyList<TAttachment> originalAttachments, IReadOnlyList<TAttachment> currentAttachments) =>
        currentContext == originalContext && currentVisit == originalVisit && currentText == originalText &&
        Equals(currentReply, originalReply) && currentAttachments.SequenceEqual(originalAttachments);
}
