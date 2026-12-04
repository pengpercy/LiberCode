using System.Collections.Concurrent;
using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class DelegationTerminalNotificationTests
{
    [Fact]
    public async Task GenericChildSettlesAndOffersItsParentResultOnceDespiteDuplicateTerminalNotifications()
    {
        var engine = new InMemoryOrchestrationEngine();
        var selection = new ModelSelection("fixture", ProviderDriverKind.Codex, "offline", "");
        var parent = engine.CreateThread("fixture", "Fixture", "Parent", selection, RuntimeMode.Auto);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var fakeRunner = new TaskCompletionSource<DelegationResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var settlement = new TaskCompletionSource<DelegatedTaskRecord>(TaskCreationOptions.RunContinuationsAsynchronously);
        var settledReports = new ConcurrentQueue<DelegatedTaskRecord>();
        var changedReports = new ConcurrentQueue<DelegatedTaskRecord>();

        using var coordinator = new DelegationCoordinator(engine, (_, ct) => fakeRunner.Task.WaitAsync(ct));
        coordinator.TaskChanged += changedReports.Enqueue;
        coordinator.TaskSettled += task =>
        {
            settledReports.Enqueue(task);
            settlement.TrySetResult(task);
        };

        var child = coordinator.Start(new(parent, "offline-parent-run", Path.GetFullPath(Path.GetTempPath()), selection,
            "Return only a fixture result.", "Generic child", DelegationIsolation.Shared, parent.RuntimeMode, parent.InteractionMode));
        var childId = child.ChildThreadId!;
        coordinator.ReportRunState(childId, DelegatedTaskState.Running);
        coordinator.ReportRunState(childId, DelegatedTaskState.Waiting, "waiting-approval");

        // Only local settlement with the fake runner's full result can offer a wake.
        coordinator.ReportRunState(childId, DelegatedTaskState.Completed);
        coordinator.ReportRunState(childId, DelegatedTaskState.Completed, "spurious-approval");
        Assert.Empty(settledReports);
        Assert.Empty(coordinator.ParentsWithPendingResults());
        Assert.Equal(DelegatedTaskState.Waiting, coordinator.GetTask(child.TaskId)!.State);

        fakeRunner.SetResult(new(DelegatedTaskState.Completed, "Authoritative fake child summary"));
        var original = await settlement.Task.WaitAsync(timeout.Token);
        Assert.Equal(DelegatedTaskState.Completed, original.State);
        Assert.Equal("Authoritative fake child summary", original.Summary);
        Assert.NotNull(original.CompletedAt);
        Assert.NotNull(original.StartedAt);
        Assert.Null(original.PendingApprovalId);
        Assert.Equal([parent.ThreadId], coordinator.ParentsWithPendingResults());

        var progressCount = changedReports.Count;
        coordinator.ReportRunState(childId, DelegatedTaskState.Completed);
        coordinator.ReportRunState(childId, DelegatedTaskState.Failed);
        coordinator.ReportRunState(childId, DelegatedTaskState.Running);
        Assert.Equal(original, coordinator.GetTask(child.TaskId));
        Assert.Equal(progressCount, changedReports.Count);
        Assert.Equal(original, Assert.Single(settledReports));

        coordinator.MarkWakeDelivered(child.TaskId);
        coordinator.MarkWakeDelivered(child.TaskId);
        coordinator.ReportRunState(childId, DelegatedTaskState.Completed);
        Assert.Equal(original with { WakeDelivered = true }, coordinator.GetTask(child.TaskId));
        Assert.Empty(coordinator.ParentsWithPendingResults());
        Assert.Equal(original, Assert.Single(settledReports));
    }
}
