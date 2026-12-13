using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class ProviderTurnPresentationTests
{
    [Theory]
    [InlineData(ThreadStatus.Failed, false, false, "未能准备本轮。")]
    [InlineData(ThreadStatus.Failed, true, false, "提供方执行失败。")]
    [InlineData(ThreadStatus.Failed, true, true, "本地收尾失败。")]
    public void FailureReasonDistinguishesPreparationProviderAndSettlement(
        ThreadStatus status, bool started, bool completed, string expected)
    {
        Assert.Equal(expected, ProviderTurnPresentation.Label(status, started, completed, isSettling: true));
        Assert.Equal(new TurnNotice(TurnNoticeKind.Failed, expected),
            ProviderTurnPresentation.FinalNotice(status, started, completed));
    }

    [Theory]
    [InlineData(ThreadStatus.Interrupted, "本轮已停止。")]
    [InlineData(ThreadStatus.Cancelled, "本轮已取消。")]
    public void InterruptedAttemptHasASeparateTypedNotice(ThreadStatus status, string expected)
    {
        Assert.Equal(expected, ProviderTurnPresentation.Label(status, providerStarted: false));
        Assert.Equal(new TurnNotice(TurnNoticeKind.Interrupted, expected),
            ProviderTurnPresentation.FinalNotice(status, providerStarted: true));
    }

    [Theory]
    [InlineData(ThreadStatus.Failed, true, false, true, "提供方未返回完成状态。")]
    [InlineData(ThreadStatus.Failed, true, false, false, "提供方执行失败。")]
    [InlineData(ThreadStatus.Failed, false, false, true, "未能准备本轮。")]
    [InlineData(ThreadStatus.Failed, true, true, true, "本地收尾失败。")]
    [InlineData(ThreadStatus.Completed, true, true, true, null)]
    [InlineData(ThreadStatus.Interrupted, true, false, true, "本轮已停止。")]
    [InlineData(ThreadStatus.Cancelled, true, false, true, "本轮已取消。")]
    public void OnlyAnObservedEarlyStreamEndOnAFailedStartedRunHasTheSpecificLabel(
        ThreadStatus status, bool started, bool completed, bool endedEarly, string? label)
    {
        var execution = new TurnExecutionInfo(new("fixture", ProviderDriverKind.Codex, "offline", ""), null, null,
            Status: status, Started: started, ProviderCompletedAt: completed ? DateTimeOffset.UnixEpoch : null)
        { ProviderStreamEndedEarly = endedEarly };
        Assert.Equal(label, ProviderTurnPresentation.Label(execution));
    }

    [Fact]
    public void ConfirmedProviderCompletionOnlyShowsAStatusDuringSettlement()
    {
        Assert.Null(ProviderTurnPresentation.Label(ThreadStatus.Running, providerStarted: true, isSettling: true));
        Assert.Equal("提供方已完成，正在收尾。",
            ProviderTurnPresentation.Label(ThreadStatus.Running, providerStarted: true, providerCompleted: true, isSettling: true));
        Assert.Null(ProviderTurnPresentation.Label(ThreadStatus.Completed, providerStarted: true, providerCompleted: true));
        Assert.Null(ProviderTurnPresentation.FinalNotice(ThreadStatus.Completed, providerStarted: true, providerCompleted: true));
    }
}
