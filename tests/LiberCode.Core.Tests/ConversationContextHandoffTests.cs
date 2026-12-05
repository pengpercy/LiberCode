using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class ConversationContextHandoffTests
{
    private static readonly ModelSelection A = new("a", ProviderDriverKind.Codex, "model-a", "");
    private static readonly ModelSelection B = new("b", ProviderDriverKind.Claude, "model-b", "");
    private static readonly ModelSelection C = new("c", ProviderDriverKind.Codex, "model-c", "");
    private const string ActualHandoff = "full_thread_summary";

    [Fact]
    public void PendingFollowsLatestRealAttemptAndClearsWhenSwitchingBack()
    {
        ChatTurnRecord[] history = [Turn(new(A, null, null)), Turn(new(B, A, null, Started: false))];
        Assert.Equal(new ConversationHandoffPresentation(A, B, ConversationHandoffState.Pending),
            ConversationContextHandoff.Pending(history, B, targetUsable: true));
        Assert.Null(ConversationContextHandoff.Pending(history, A with { ModelId = "other" }, targetUsable: true));
        Assert.Null(ConversationContextHandoff.Pending(history, B, targetUsable: false));
        Assert.Null(ConversationContextHandoff.Pending([], B, targetUsable: true));
    }

    [Fact]
    public void OnlyAnExplicitVerifiedSameDriverContinuationScopeSuppressesCrossInstancePreview()
    {
        ChatTurnRecord[] history = [Turn(new(A, null, null, ContinuationScope: "trusted"))];
        Assert.NotNull(ConversationContextHandoff.Pending(history, C, targetUsable: true));
        Assert.NotNull(ConversationContextHandoff.Pending(history, C, targetUsable: true, "different"));
        Assert.Null(ConversationContextHandoff.Pending(history, C, targetUsable: true, "trusted"));
        Assert.NotNull(ConversationContextHandoff.Pending(history, B, targetUsable: true, "trusted"));
    }

    [Fact]
    public void CommittedLiveDestinationPreventsDuplicatePreviewButDoesNotPreventAnotherDraftPick()
    {
        ChatTurnRecord[] history = [Turn(new(A, null, null))];
        TurnExecutionInfo live = new(B, A, ActualHandoff, Status: ThreadStatus.Starting, ContextTransferAttached: true);
        Assert.NotNull(ConversationContextHandoff.Pending(history, B, true, liveExecution: live with { Handoff = null }));
        Assert.Null(ConversationContextHandoff.Pending(history, B, true, liveExecution: live));
        Assert.Equal(new ConversationHandoffPresentation(B, C, ConversationHandoffState.Pending),
            ConversationContextHandoff.Pending(history, C, true, liveExecution: live));
    }

    [Theory]
    [InlineData(ThreadStatus.Starting, ConversationHandoffState.InProgress)]
    [InlineData(ThreadStatus.Completed, ConversationHandoffState.Completed)]
    [InlineData(ThreadStatus.Failed, ConversationHandoffState.Failed)]
    [InlineData(ThreadStatus.Interrupted, ConversationHandoffState.Failed)]
    [InlineData(ThreadStatus.Cancelled, ConversationHandoffState.Failed)]
    public void ActualTransferUsesRecordedRunStatus(ThreadStatus status, ConversationHandoffState expected)
    {
        TurnExecutionInfo actual = new(B, A, ActualHandoff, Status: status, ContextTransferAttached: true,
            ProviderCompletedAt: status == ThreadStatus.Completed ? DateTimeOffset.UnixEpoch : null);
        Assert.Equal(new ConversationHandoffPresentation(A, B, expected), ConversationContextHandoff.Committed(actual));
        Assert.Null(ConversationContextHandoff.Committed(actual with { Handoff = null }));
        Assert.Null(ConversationContextHandoff.Committed(actual with { ContextTransferAttached = false }));
        Assert.Null(ConversationContextHandoff.Committed(actual with { Status = ThreadStatus.Completed, ProviderCompletedAt = null }));
        Assert.Null(ConversationContextHandoff.Committed(actual with { Started = false }));
        Assert.Null(ConversationContextHandoff.Committed(actual with { FreshContext = true }));
        Assert.Null(ConversationContextHandoff.Committed(actual with { Selection = A }));
    }

    private static ChatTurnRecord Turn(TurnExecutionInfo execution) =>
        new("turn", "prompt", "", "", "", "", "", [], [], Execution: execution);
}
