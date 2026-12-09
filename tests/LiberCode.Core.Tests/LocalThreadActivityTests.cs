using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class LocalThreadActivityTests
{
    [Theory] // T3 agentAwareness.test.ts:160–171 (the native view handles settled history placement).
    [InlineData(ThreadStatus.Starting, LocalThreadActivityPhase.Starting)]
    [InlineData(ThreadStatus.Running, LocalThreadActivityPhase.Running)]
    [InlineData(ThreadStatus.Waiting, LocalThreadActivityPhase.Running)]
    public void LiveStatusesStayPresentWithoutInventingApproval(ThreadStatus status, LocalThreadActivityPhase phase) =>
        Assert.Equal(phase, LocalThreadActivity.Resolve(status, false, false, false, false));

    [Theory] // T3 :173–194 and :226–242; only already-owned request evidence reaches the helper.
    [InlineData(ThreadStatus.Completed, true, LocalThreadActivityPhase.WaitingForInput)]
    [InlineData(ThreadStatus.Completed, false, LocalThreadActivityPhase.WaitingForApproval)]
    [InlineData(ThreadStatus.Running, true, LocalThreadActivityPhase.WaitingForInput)]
    public void ExplicitRequestHasPriorityOverTerminalOrLiveRunStatus(ThreadStatus status, bool input, LocalThreadActivityPhase phase) =>
        Assert.Equal(phase, LocalThreadActivity.Resolve(status, input, !input, false, false));

    [Fact] // Native subagent subset of T3 :196–224.
    public void OwnedChildKeepsParentActivityVisibleAndExactChildApprovalTakesPriority()
    {
        Assert.Equal(LocalThreadActivityPhase.Running, LocalThreadActivity.Resolve(ThreadStatus.Completed, false, false, true, false));
        Assert.Equal(LocalThreadActivityPhase.WaitingForApproval, LocalThreadActivity.Resolve(ThreadStatus.Completed, false, false, true, true));
        Assert.Equal(LocalThreadActivityPhase.Inactive, LocalThreadActivity.Resolve(ThreadStatus.Completed, false, false, false, false));
    }
}
