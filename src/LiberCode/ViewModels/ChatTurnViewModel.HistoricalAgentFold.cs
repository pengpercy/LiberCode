using LiberCode.Contracts;
using LiberCode.Core.Orchestration;

namespace LiberCode.ViewModels;

public sealed partial class ChatTurnViewModel
{
    // Only the initial historical factory can install an exact local receipt.
    // A completed-card notification never grants visibility-fold authority.
    private sealed record HistoricalAgentFoldOwner(ChatTurnRecord Record, string ThreadId,
        IReadOnlyList<HistoricalAgentCard> Cards);
    private HistoricalAgentFoldOwner? _historicalAgentFoldOwner;
    private bool _ownedHistoricalCardsFolded;

    // HasHistoricalAgents continues to describe the actual cards, even hidden
    // ones. Other native display/ownership policies must not mistake a fold
    // for absence of a child.
    public bool ShowHistoricalAgentCards => HasHistoricalAgents &&
        (!_ownedHistoricalCardsFolded || !ShowWorkHeader);

    internal bool CanAdmitHistoricalAgentFold(string parentThreadId)
    {
        if (IsLive || IsReadOnlyConversation || Record.IsInherited || !ShowWorkHeader ||
            string.IsNullOrWhiteSpace(parentThreadId) ||
            Record.Execution is not { Started: true, Status: ThreadStatus.Completed,
                ApplicationRunId: { Length: > 0 } run, IsAgentWake: false, DeliveryRunId: null,
                SenderThreadId: null, ComposerQueueId: null, ScheduledPrompt: null,
                UsageLimit: null, UsageLimitAnchor: null, UsageLimitRecoveryOf: null,
                ProviderRetry: null, ResumeRefusal: null, ProviderRequestTooLarge: false,
                ProviderStreamEndedEarly: false, FreshContext: false, ContextTransferAttached: false,
                SharedContinuation: false, Handoff: null, CodexUserStoppedNativeTurnId: null,
                ClaudeContextCompaction: null, ClaudeChecklistReplaces: null, GitCheckpoint: null } execution ||
            execution.DeliveredTaskIds is { Count: > 0 } || execution.CodexAsyncQuestions is { Count: > 0 } ||
            Record.ReplyTo is not null || Record.ReferencedFiles.Count != 0 || Record.Attachments is { Count: > 0 } ||
            Record.Notices is { Count: > 0 } || DisplaySteers.Count != 0 ||
            string.IsNullOrWhiteSpace(Record.UserMessage) ||
            Record.WorkLog is not { IsContinuation: false, ProgressMessages.Count: 0 } work ||
            string.IsNullOrWhiteSpace(work.FinalMarkdown) ||
            !string.Equals(Record.AssistantMarkdown, work.FinalMarkdown, StringComparison.Ordinal) ||
            Record.Activities is not [{ Kind: ActivityKind.Command, Lifecycle: TurnActivityLifecycle.Completed,
                CommandExitCode: 0, GeneratedImage: null, GeneratedImageSourceKey: null, Plan: null } command] ||
            VisibleActivities is not [TurnActivityViewModel visible] || !ReferenceEquals(visible.Item, command) ||
            HistoricalAgents.Count is < 1 or > 16)
            return false;

        var taskIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var card in HistoricalAgents)
        {
            var task = card.Row.Task;
            if (card.Row.Approval is not null || task.IsNative || task.IsActive || task.WakeParent ||
                task.InterruptedByHostExit || task.PendingApprovalId is not null ||
                task.State != DelegatedTaskState.Completed || task.CompletedAt is null ||
                string.IsNullOrWhiteSpace(task.TaskId) || !taskIds.Add(task.TaskId) ||
                string.IsNullOrWhiteSpace(task.ChildThreadId) ||
                !string.Equals(task.ParentThreadId, parentThreadId, StringComparison.Ordinal) ||
                !string.Equals(task.ParentRunId, run, StringComparison.Ordinal))
                return false;
        }
        return true;
    }

    // The caller has checked the real initial historical factory's exact
    // durable parent/card/child/local-project receipt. No such authority is
    // inherited by replacement card arrays or revised turn records.
    internal void AdoptInitialOwnedHistoricalAgentFold(string parentThreadId)
    {
        if (_historicalAgentFoldOwner is not null || !CanAdmitHistoricalAgentFold(parentThreadId)) return;
        _historicalAgentFoldOwner = new(Record, parentThreadId, HistoricalAgents);
        SetOwnedHistoricalCardsFolded(!ShowWorkDetails);
    }

    internal bool HasOwnedHistoricalAgentFoldParent(string? parentThreadId) =>
        _historicalAgentFoldOwner is { } owner &&
        string.Equals(owner.ThreadId, parentThreadId, StringComparison.Ordinal) && OwnsHistoricalAgentFold();

    internal void RetireHistoricalAgentFoldIfOwnerChanged(string? parentThreadId, ChatTurnRecord record)
    {
        if (_historicalAgentFoldOwner is { } owner &&
            (!string.Equals(owner.ThreadId, parentThreadId, StringComparison.Ordinal) ||
                !ReferenceEquals(owner.Record, record) || !ReferenceEquals(owner.Record, Record)))
            RetireOwnedHistoricalAgentFold();
    }

    private bool OwnsHistoricalAgentFold() =>
        _historicalAgentFoldOwner is { } owner && ReferenceEquals(owner.Record, Record) &&
        ReferenceEquals(owner.Cards, HistoricalAgents) && CanAdmitHistoricalAgentFold(owner.ThreadId);

    private void SetOwnedHistoricalCardsFolded(bool folded)
    {
        if (_ownedHistoricalCardsFolded == folded) return;
        _ownedHistoricalCardsFolded = folded;
        OnPropertyChanged(nameof(ShowHistoricalAgentCards));
    }

    // Any rebind retires admission. A show caused by opening work, Find or
    // successful-tool filtering also retires the hidden latch, so a later
    // automatic re-collapse/header reappearance cannot steal card focus.
    private void RetireOwnedHistoricalAgentFold()
    {
        _historicalAgentFoldOwner = null;
        SetOwnedHistoricalCardsFolded(false);
    }

    private void ReleaseOwnedHistoricalAgentFoldIfShown()
    {
        if (_ownedHistoricalCardsFolded && (!ShowWorkHeader || ShowWorkDetails || !OwnsHistoricalAgentFold()))
            SetOwnedHistoricalCardsFolded(false);
    }

    // Invoked only after the actual existing attached, visible owned work
    // header's interactive toggle; no implicit hide on a model update.
    internal void UpdateOwnedHistoricalAgentFoldFromHeader()
    {
        SetOwnedHistoricalCardsFolded(OwnsHistoricalAgentFold() && !ShowWorkDetails);
    }
}
