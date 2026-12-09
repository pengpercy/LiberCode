using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3SessionPresentationBoundaryTests
{
    [Theory] // T3 15a3ce8 apps/web/src/session-logic.test.ts:65/92; native phase and owned-stop subset.
    [InlineData(ThreadStatus.Preparing, LocalThreadActivityPhase.Starting, true, false)]
    [InlineData(ThreadStatus.Starting, LocalThreadActivityPhase.Starting, true, false)]
    [InlineData(ThreadStatus.Running, LocalThreadActivityPhase.Running, true, false)]
    [InlineData(ThreadStatus.Queued, LocalThreadActivityPhase.Queued, false, false)]
    [InlineData(ThreadStatus.Queued, LocalThreadActivityPhase.Queued, true, false)]
    [InlineData(ThreadStatus.Waiting, LocalThreadActivityPhase.Running, true, false)]
    [InlineData(ThreadStatus.Completed, LocalThreadActivityPhase.Inactive, true, true)]
    public void NativePhaseAndStopPresentationUseOnlyExistingRunEvidence(ThreadStatus status,
        LocalThreadActivityPhase phase, bool hasOwner, bool finalizing)
    {
        Assert.Equal(phase, LocalThreadActivity.Resolve(status, false, false, false, false));
        var owner = new object();
        var stale = new object();
        var state = new ComposerRunStopState();
        Assert.False(state.TryRequest("local", stale, owner, isFinalizing: false));
        Assert.Equal(hasOwner && !finalizing,
            state.TryRequest("local", owner, hasOwner ? owner : null, isFinalizing: finalizing));
    }

    [Fact] // T3 :1133–1155; native expresses terminal failure via a dedicated lifecycle value.
    public void TerminalFailureWithKnownBadExitCodeKeepsCommandRowWithoutInventingOutput()
    {
        const string label = "foo";
        var rendering = new ToolActivityProjection();
        var rows = new List<TurnActivityItem>();
        rendering.Apply(rows, new("tool", ActivityKind.Command, label, "", "started"), "tool", label, completed: false);
        var failed = TimelineToolOutput.CommandIndicatesFailure(2, null);
        Assert.True(failed);
        Assert.False(TimelineToolOutput.CommandIndicatesFailure(0, null));
        rendering.Apply(rows, new("tool", ActivityKind.Command, label, "", "done",
            Lifecycle: failed ? TurnActivityLifecycle.Failed : TurnActivityLifecycle.Completed), "tool", label, completed: true);
        var row = Assert.Single(rows);
        Assert.Equal(TurnActivityLifecycle.Failed, row.Lifecycle);
        Assert.Equal(label, row.Title);
        Assert.Null(row.CommandOutput);
        Assert.Empty(row.Detail);
    }

    [Fact] // T3 :1501/:1536; native per-turn checklist slot and step status, not browser artifact cache.
    public void NativePlanChangeKeepsOtherRowsEvenWhenTimestampsGoBackwards()
    {
        var before = new TurnActivityItem("before", ActivityKind.Tool, "Inspect", "", "later-clock");
        var after = new TurnActivityItem("after", ActivityKind.Command, "Check", "", "earlier-clock");
        var plan = new ProviderTurnPlan(ProviderTurnPlanKind.TodoList, "turn", "First description",
            [new("Review", ProviderPlanStepStatus.Pending)], "");
        List<TurnActivityItem> rows = [before];
        Assert.True(ProviderTurnPlanProjection.Apply(rows, plan, "original-plan"));
        rows.Add(after);
        var originalPlanRow = rows[1];
        var revised = plan with { Explanation = "Revised description" };
        Assert.True(ProviderTurnPlanProjection.Apply(rows, revised, "different-clock"));
        Assert.NotSame(originalPlanRow, rows[1]);
        Assert.Equal(originalPlanRow.Id, rows[1].Id);
        Assert.Equal("original-plan", rows[1].Timestamp);
        Assert.Same(before, rows[0]);
        Assert.Same(after, rows[2]);

        var statusOnly = revised with { Steps = [new("Review", ProviderPlanStepStatus.Completed)] };
        var latestPlanRow = rows[1];
        Assert.True(ProviderTurnPlanProjection.Apply(rows, statusOnly, "status-only"));
        Assert.False(ProviderTurnPlanProjection.Apply(rows, statusOnly, "replayed"));
        Assert.NotSame(latestPlanRow, rows[1]);
        Assert.True(Assert.Single(rows[1].Plan!.Steps).IsCompleted);
        Assert.Same(before, rows[0]);
        Assert.Same(after, rows[2]);
    }

    [Fact] // T3 :1593: native can distinguish a wake for prompt/history presentation.
    public void AutomaticWakeCannotBecomeNativeUserPromptHistory()
    {
        var selection = new ModelSelection("fixture", ProviderDriverKind.Codex, "model", "");
        var work = new[] { new TurnActivityItem("wake", ActivityKind.Tool, "Delegated task finished", "", "fixture") };
        var source = new ChatTurnRecord("turn", "Synthetic wake input", "", "", "", "", "fixture", work, [],
            Execution: new(selection, null, null, IsAgentWake: true));
        Assert.False(ComposerPromptHistory.CanRecall(source));
        Assert.Empty(ComposerPromptHistory.NewestFirst([source]));
        var ordinary = source with { Execution = source.Execution! with { IsAgentWake = false } };
        Assert.Equal(ordinary.UserMessage, Assert.Single(ComposerPromptHistory.NewestFirst([source, ordinary])).Text);
        Assert.Same(work[0], Assert.Single(source.Activities));
    }
}
