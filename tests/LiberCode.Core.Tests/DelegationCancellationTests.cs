using System.Collections.Concurrent;
using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class DelegationCancellationTests
{
    [Fact]
    public async Task DuplicateCancelPreservesFirstDecisionAndStopsOnlyItsOwnBranch()
    {
        var directory = Directory.CreateTempSubdirectory("lc-delegation-cancel-");
        try
        {
            var engine = new InMemoryOrchestrationEngine();
            var selection = new ModelSelection("fake", ProviderDriverKind.Codex, "offline-model", "");
            var parent = engine.CreateThread("fixture", "Fixture", "Parent", selection, RuntimeMode.Auto);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            var stopped = new ConcurrentDictionary<string, TaskCompletionSource>(StringComparer.Ordinal);
            var settled = new ConcurrentQueue<DelegatedTaskRecord>();

            using var coordinator = new DelegationCoordinator(engine, async (execution, ct) =>
            {
                var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                Assert.True(stopped.TryAdd(execution.Task.TaskId, gate));
                using var callback = ct.Register(() => gate.TrySetResult());
                await gate.Task.WaitAsync(timeout.Token);
                ct.ThrowIfCancellationRequested();
                return new(DelegatedTaskState.Completed, "Offline fixture completed.");
            });
            coordinator.TaskSettled += settled.Enqueue;

            var branch = Start(parent, "cancelled branch");
            var childThread = engine.GetThread(branch.ChildThreadId!)!;
            var nested = Start(childThread, "nested branch");
            var sibling = Start(parent, "independent branch");

            coordinator.ReportRunState(branch.ChildThreadId!, DelegatedTaskState.Running);
            coordinator.ReportRunState(branch.ChildThreadId!, DelegatedTaskState.Waiting, "fixture-approval");
            coordinator.ReportRunState(nested.ChildThreadId!, DelegatedTaskState.Running);
            coordinator.ReportRunState(sibling.ChildThreadId!, DelegatedTaskState.Running);

            var waiting = await coordinator.WaitAsync(branch.TaskId, TimeSpan.FromSeconds(2), timeout.Token);
            Assert.False(waiting.TimedOut);
            Assert.Equal(DelegatedTaskState.Waiting, waiting.Task.State);
            Assert.Equal("fixture-approval", waiting.Task.PendingApprovalId);
            Assert.NotNull(waiting.Task.StartedAt);

            var first = coordinator.Cancel(branch.TaskId, "First cancel");
            await Task.WhenAll(stopped[branch.TaskId].Task, stopped[nested.TaskId].Task).WaitAsync(timeout.Token);
            var duplicate = coordinator.Cancel(branch.TaskId, "Do not replace the first reason");

            Assert.Equal(first, duplicate);
            Assert.Equal(DelegatedTaskState.Cancelled, first.State);
            Assert.Equal("First cancel", first.Summary);
            Assert.NotNull(first.CompletedAt);
            Assert.Null(first.PendingApprovalId);
            Assert.Equal(waiting.Task.StartedAt, first.StartedAt);

            coordinator.ReportRunState(branch.ChildThreadId!, DelegatedTaskState.Waiting, "late-approval");
            Assert.Equal(first, coordinator.GetTask(branch.TaskId));
            var nestedResult = coordinator.GetTask(nested.TaskId)!;
            Assert.Equal(DelegatedTaskState.Cancelled, nestedResult.State);
            Assert.False(nestedResult.WakeParent);
            Assert.Equal(DelegatedTaskState.Running, coordinator.GetTask(sibling.TaskId)!.State);
            Assert.False(stopped[sibling.TaskId].Task.IsCompleted);
            Assert.Equal([parent.ThreadId], coordinator.ParentsWithPendingResults());
            Assert.Single(settled, task => task.TaskId == branch.TaskId);
            Assert.Single(settled, task => task.TaskId == nested.TaskId);
            Assert.DoesNotContain(settled, task => task.TaskId == sibling.TaskId);
            coordinator.MarkWakeDelivered(branch.TaskId);
            Assert.Empty(coordinator.ParentsWithPendingResults());

            DelegatedTaskRecord Start(ThreadRecord owner, string title) =>
                coordinator.Start(new(owner, "fixture-run", directory.FullName, selection,
                    "Return the fixture result.", title, DelegationIsolation.Shared, owner.RuntimeMode, owner.InteractionMode));
        }
        finally { directory.Delete(recursive: true); }
    }
}
