using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3NativeProviderEventProjectionTests
{
    [Fact]
    public void PassiveLifecycleReplayOnlyMergesWithExactIdAndDoesNotRegressFailure()
    {
        var rows = new List<TurnActivityItem>();
        var projection = new ToolActivityProjection();
        var pending = new TurnActivityItem("first", ActivityKind.FileEdit, "Edit fixture", "", "00:01",
            Lifecycle: TurnActivityLifecycle.Running);
        var other = pending with { Id = "second", Timestamp = "00:02" };
        Assert.True(projection.Apply(rows, pending, "activity:first", "edit", completed: false));
        Assert.False(projection.Apply(rows, pending with { }, "activity:first", "edit", completed: false));
        Assert.True(projection.Apply(rows, other, "activity:second", "edit", completed: false));
        var failed = pending with
        {
            Lifecycle = TurnActivityLifecycle.Failed, Detail = "Synthetic failure", ChangedFiles = ["fixture.txt"]
        };
        Assert.True(projection.Apply(rows, failed, "activity:first", "edit", completed: true));
        Assert.False(projection.Apply(rows, failed with { ChangedFiles = ["fixture.txt"] }, "activity:first", "edit", completed: true));
        Assert.False(projection.Apply(rows, pending, "activity:first", "edit", completed: false));

        Assert.Collection(rows,
            first =>
            {
                Assert.Equal("first", first.Id);
                Assert.Equal("Synthetic failure", first.Detail);
                Assert.Equal(TurnActivityLifecycle.Failed, first.Lifecycle);
                Assert.Equal("fixture.txt", Assert.Single(first.ChangedFiles!));
            },
            second =>
            {
                Assert.Equal("second", second.Id);
                Assert.Equal(TurnActivityLifecycle.Running, second.Lifecycle);
            });
    }

    [Fact]
    public void FailedTerminalNoticeIsSeparateFromAlreadyRenderedReply()
    {
        var reply = new KeyedReplyProjection();
        Assert.True(reply.Apply("fixture-message", "Previously shown answer", false, 1, "00:01", out _));
        var statusLabel = ProviderTurnPresentation.Label(ThreadStatus.Failed,
            providerStarted: true, providerCompleted: false);
        Assert.Equal("提供方执行失败。", statusLabel);
        Assert.Equal("Previously shown answer", reply.FinalText);
        Assert.Empty(reply.Progress);
    }

    [Fact]
    public void ConfirmedFollowupDisplayBoundaryKeepsPreviousAssistantMessageBeforeLaterReply()
    {
        var reply = new KeyedReplyProjection();
        Assert.True(reply.Apply("before", "Assistant before fixture follow-up", false, 2, "00:02", out _));
        Assert.True(reply.SealForUserInput());
        Assert.Equal("", reply.FinalText);
        Assert.True(reply.Apply("after", "Assistant after fixture follow-up", false, 4, "00:04", out _));
        Assert.True(reply.Apply("before", "Revised earlier assistant text", true, 5, "00:05", out var progressChanged));
        Assert.True(progressChanged);
        var earlier = Assert.Single(reply.Progress);
        Assert.Equal(2, earlier.AfterActivityCount);
        Assert.Equal("Revised earlier assistant text", earlier.Markdown);
        Assert.Equal("Assistant after fixture follow-up", reply.FinalText);
    }
}
