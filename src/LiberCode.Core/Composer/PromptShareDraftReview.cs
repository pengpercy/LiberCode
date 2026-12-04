namespace LiberCode.Core.Composer;

public enum PromptShareDraftChoice { Pending, Cancel, ApplyToDraft }
public enum PromptShareDraftStatus
{
    ConfirmationRequired,
    Cancelled,
    DestinationChanged,
    DraftOccupied,
    Ready,
    Applied,
    DestinationUnavailableOrOccupied,
}

public sealed record PromptShareDraftSnapshot(string ThreadId, string Text, bool HasReply, bool HasAttachments);
public sealed record PromptShareDraftPlan(PromptShareDraftStatus Status, string? Body = null);

/// <summary>A local share preview scoped to an existing conversation; it carries no routing or send action.</summary>
public sealed class PromptShareDraftReview
{
    private PromptShareDraftReview(string threadId, PromptSharePreview preview)
    {
        ThreadId = threadId;
        Preview = preview;
    }

    public string ThreadId { get; }
    public PromptSharePreview Preview { get; }

    public static (PromptShareDraftReview? Review, PromptSharePreviewError Error) Prepare(string threadId, string? input)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(threadId);
        var parsed = PromptSharePreviewParser.Parse(input);
        return (parsed.Preview is { } preview ? new(threadId, preview) : null, parsed.Error);
    }

    /// <summary>Plans only a manual insertion into an unchanged, visibly empty composer.</summary>
    public PromptShareDraftPlan Plan(PromptShareDraftChoice choice, PromptShareDraftSnapshot? current)
    {
        if (choice == PromptShareDraftChoice.Cancel) return new(PromptShareDraftStatus.Cancelled);
        if (choice != PromptShareDraftChoice.ApplyToDraft) return new(PromptShareDraftStatus.ConfirmationRequired);
        if (current is null || !string.Equals(current.ThreadId, ThreadId, StringComparison.Ordinal))
            return new(PromptShareDraftStatus.DestinationChanged);
        if (current.Text is not { Length: 0 } || current.HasReply || current.HasAttachments)
            return new(PromptShareDraftStatus.DraftOccupied);
        return new(PromptShareDraftStatus.Ready, Preview.Body);
    }
}
