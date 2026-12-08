using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class ChildConversationStateTests
{
    private static readonly ModelSelection Selection = new("codex", ProviderDriverKind.Codex, "fixture", "");

    [Fact]
    public void NativeActivePresentationRequiresTheExactParentTurnAndProviderOwner()
    {
        var active = TaskRecord(DelegatedTaskState.Running) with
        {
            IsNative = true, ChildThreadId = null, ParentRunId = "turn-new", NativeScope = "turn-new"
        };
        Assert.True(ChildConversationState.CanProjectNativeActivity(active, "parent", "turn-new", Selection));
        Assert.True(ChildConversationState.CanProjectNativeActivity(active with
            { State = DelegatedTaskState.Starting, Selection = Selection with { ModelId = "child-model" } },
            "parent", "turn-new", Selection));
        Assert.False(ChildConversationState.CanProjectNativeActivity(active, "different-parent", "turn-new", Selection));
        Assert.False(ChildConversationState.CanProjectNativeActivity(active, "parent", "turn-old", Selection));
        Assert.False(ChildConversationState.CanProjectNativeActivity(active with { NativeScope = "turn-old" }, "parent", "turn-new", Selection));
        Assert.False(ChildConversationState.CanProjectNativeActivity(active, "parent", null, Selection));
        Assert.False(ChildConversationState.CanProjectNativeActivity(active, "parent", "turn-new", Selection with { InstanceId = "foreign" }));
        Assert.False(ChildConversationState.CanProjectNativeActivity(active, "parent", "turn-new", Selection with { Driver = ProviderDriverKind.Claude }));
        Assert.False(ChildConversationState.CanProjectNativeActivity(active with { State = DelegatedTaskState.Completed },
            "parent", "turn-new", Selection));
    }

    [Fact]
    public void NativeElapsedUsesCurrentActivationForLiveRowsAndNeverAgesUnknownTerminalRows()
    {
        var start = new DateTimeOffset(2026, 9, 21, 12, 0, 0, TimeSpan.Zero);
        var previousCompletion = start.AddSeconds(10);
        var now = start.AddHours(1);
        var row = TaskRecord(DelegatedTaskState.Completed) with { StartedAt = start };
        Assert.Null(ChildConversationState.Elapsed(row, now));
        Assert.Equal(TimeSpan.FromSeconds(10), ChildConversationState.Elapsed(row with { CompletedAt = previousCompletion }, now));
        Assert.Equal(TimeSpan.FromHours(1), ChildConversationState.Elapsed(
            row with { State = DelegatedTaskState.Running, CompletedAt = previousCompletion }, now));
        Assert.Null(ChildConversationState.Elapsed(row with { State = DelegatedTaskState.Running, StartedAt = null }, now));
    }

    [Fact]
    public void NativeWireIdentityCanRepeatInAPersistentSessionWithoutOverwritingAnotherTurnOrParent()
    {
        using var coordinator = NewCoordinator();
        coordinator.ApplyNative("parent", "first", "wire", "First", Selection,
            DelegatedTaskState.Running, null, isStart: true, identityScope: "home");
        coordinator.ApplyNative("parent", "first", "wire", "First", Selection,
            DelegatedTaskState.Completed, "old result", identityScope: "home:reported-session");
        var old = Assert.Single(coordinator.ListByParent("parent"));

        coordinator.ApplyNative("parent", "next", "wire", "Next", Selection,
            DelegatedTaskState.Running, null, isStart: true, identityScope: "home:reported-session");
        coordinator.ApplyNative("nested", "first", "wire", "Nested child", Selection,
            DelegatedTaskState.Waiting, null, identityScope: "home:reported-session");

        coordinator.ApplyNative("parent", "first", "wire", "Stale start", Selection,
            DelegatedTaskState.Starting, null, isStart: true, identityScope: "home:reported-session");
        coordinator.ApplyNative("parent", "first", "wire", "Stale terminal result", Selection,
            DelegatedTaskState.Failed, "stale", identityScope: "home:reported-session");
        coordinator.InterruptNative("parent", "first");

        var staysOld = coordinator.GetTask(old.TaskId);
        Assert.Equal(old, staysOld);
        var next = Assert.Single(coordinator.ListByParent("parent"), task => task.ParentRunId == "next");
        Assert.NotEqual(old.TaskId, next.TaskId);
        Assert.NotNull(next.StartedAt);
        Assert.Equal(DelegatedTaskState.Running, next.State);
        Assert.Equal(DelegatedTaskState.Waiting, Assert.Single(coordinator.ListByParent("nested")).State);
    }

    [Fact]
    public async Task ParentDoesNotWaitForNativeChildrenAndInterruptsOnlyExactActiveAttempt()
    {
        using var coordinator = NewCoordinator();
        coordinator.ApplyNative("parent", "first", "a", null, Selection, DelegatedTaskState.Running, null);
        coordinator.ApplyNative("parent", "first", "b", null, Selection, DelegatedTaskState.Waiting, "partial");
        coordinator.ApplyNative("parent", "other", "b", null, Selection, DelegatedTaskState.Running, null);
        await coordinator.AwaitChildUpdateAsync("parent", CancellationToken.None)
            .WaitAsync(TimeSpan.FromSeconds(2));

        coordinator.InterruptNative("parent", "first");
        var rows = coordinator.ListByParent("parent");
        Assert.Equal(2, rows.Count(task => task.State == DelegatedTaskState.Interrupted));
        Assert.Equal(DelegatedTaskState.Running, Assert.Single(rows, task => task.NativeScope == "other").State);
        Assert.Equal("partial", Assert.Single(rows, task => task.Summary is not null).Summary);
    }

    [Fact]
    public void LateNativeSummaryDoesNotChangeTerminalTimeOrPublishAnotherSettlement()
    {
        using var coordinator = NewCoordinator();
        var settled = 0;
        coordinator.TaskSettled += _ => settled++;
        coordinator.ApplyNative("parent", "turn", "wire", null, Selection, DelegatedTaskState.Running, null);
        coordinator.ApplyNative("parent", "turn", "wire", null, Selection, DelegatedTaskState.Completed, null);
        var before = Assert.Single(coordinator.ListByParent("parent"));

        coordinator.ApplyNative("parent", "turn", "wire", null, Selection, DelegatedTaskState.Completed, "summary");
        coordinator.ApplyNative("parent", "turn", "wire", null, Selection, DelegatedTaskState.Completed, "untrusted replay");
        var after = Assert.Single(coordinator.ListByParent("parent"));
        Assert.Equal(1, settled);
        Assert.Equal("summary", after.Summary);
        Assert.Equal(before.StartedAt, after.StartedAt);
        Assert.Equal(before.CompletedAt, after.CompletedAt);
    }

    [Fact]
    public void OnlyAnActiveExactDelegatedRequestCanExposeItsApproval()
    {
        var task = TaskRecord(DelegatedTaskState.Waiting) with { PendingApprovalId = "shared-wire-id" };
        Assert.True(ChildConversationState.CanProjectApproval(task, "child", "shared-wire-id", true));
        Assert.False(ChildConversationState.CanProjectApproval(task, "other", "shared-wire-id", true));
        Assert.False(ChildConversationState.CanProjectApproval(task, "child", "other", true));
        Assert.False(ChildConversationState.CanProjectApproval(task, "child", "shared-wire-id", false));
        Assert.False(ChildConversationState.CanProjectApproval(task with { IsNative = true }, "child", "shared-wire-id", true));
        Assert.False(ChildConversationState.CanProjectApproval(task with { State = DelegatedTaskState.Completed }, "child", "shared-wire-id", true));
    }

    [Fact]
    public void AnOldDelegationCannotProjectTerminalStatusOverAReopenedChild()
    {
        var completed = DateTimeOffset.UnixEpoch.AddSeconds(10);
        var task = TaskRecord(DelegatedTaskState.Completed) with { CompletedAt = completed };
        Assert.True(ChildConversationState.CanProjectTerminal(task, "child", completed, false));
        Assert.False(ChildConversationState.CanProjectTerminal(task, "child", completed, true));
        Assert.False(ChildConversationState.CanProjectTerminal(task, "child", completed.AddSeconds(1), false));
        Assert.False(ChildConversationState.CanProjectTerminal(task, "other", completed, false));
    }

    [Fact]
    public void UnsupportedTimersDoNotInventActivityAndTerminalElapsedStaysFrozen()
    {
        var start = DateTimeOffset.UnixEpoch;
        Assert.Null(ChildConversationState.Elapsed(TaskRecord(DelegatedTaskState.Starting), start));
        var active = TaskRecord(DelegatedTaskState.Waiting) with { StartedAt = start };
        Assert.Equal(TimeSpan.FromSeconds(15), ChildConversationState.Elapsed(active, start.AddSeconds(15)));
        Assert.Equal(TimeSpan.Zero, ChildConversationState.Elapsed(active, start.AddSeconds(-1)));
        var terminal = active with { State = DelegatedTaskState.Completed, CompletedAt = start.AddSeconds(8) };
        Assert.Equal(TimeSpan.FromSeconds(8), ChildConversationState.Elapsed(terminal, start.AddSeconds(600)));
        Assert.Null(ChildConversationState.Elapsed(terminal with { CompletedAt = null }, start.AddSeconds(600)));
    }

    private static DelegationCoordinator NewCoordinator() => new(new InMemoryOrchestrationEngine(),
        (_, _) => Task.FromResult(new DelegationResult(DelegatedTaskState.Completed, null)));

    private static DelegatedTaskRecord TaskRecord(DelegatedTaskState state) =>
        new("task", "parent", "child", "fixture", Selection, DelegationIsolation.Shared, null,
            state, null, DateTimeOffset.UnixEpoch, null);
}
