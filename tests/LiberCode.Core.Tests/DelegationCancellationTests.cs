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
    [Fact]
    public async Task DeepAndWideCancellationClosesEachDescendantOnceBeforeAnyRunnerCallbackCanAddWork()
    {
        var engine = new InMemoryOrchestrationEngine();
        var selection = new ModelSelection("offline", ProviderDriverKind.Codex, "fixture", "");
        var parent = engine.CreateThread("fixture", "Fixture", "Root parent", selection, RuntimeMode.Auto);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var stopped = new ConcurrentDictionary<string, int>(StringComparer.Ordinal);
        var finished = new ConcurrentDictionary<string, TaskCompletionSource>(StringComparer.Ordinal);
        var notices = new ConcurrentQueue<DelegatedTaskRecord>();
        var reentrantAdmission = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        ThreadRecord branchOwner = null!;
        DelegationCoordinator coordinator = null!;
        using (coordinator = new DelegationCoordinator(engine, async (execution, ct) =>
        {
            var released = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var exit = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            Assert.True(finished.TryAdd(execution.Task.TaskId, exit));
            using var registration = ct.Register(() =>
            {
                stopped.AddOrUpdate(execution.Task.TaskId, 1, (_, count) => count + 1);
                if (execution.Task.Title == "reentrant leaf")
                {
                    try { Start(branchOwner, "must never be started"); reentrantAdmission.TrySetResult(true); }
                    catch (InvalidOperationException) { reentrantAdmission.TrySetResult(false); }
                }
                released.TrySetResult();
            });
            try { await released.Task.WaitAsync(timeout.Token); }
            finally { exit.TrySetResult(); }
            ct.ThrowIfCancellationRequested();
            return new(DelegatedTaskState.Completed, "Offline fixture");
        }))
        {
            coordinator.TaskSettled += notices.Enqueue;
            var root = Start(parent, "stop this branch");
            branchOwner = engine.GetThread(root.ChildThreadId!)!;
            var sibling = Start(parent, "not in this branch");
            var affected = new List<DelegatedTaskRecord> { root };
            var owner = branchOwner;
            for (var depth = 0; depth < 48; depth++)
            {
                var step = Start(owner, "intermediate " + depth);
                affected.Add(step);
                owner = engine.GetThread(step.ChildThreadId!)!;
            }
            for (var leaf = 0; leaf < 32; leaf++)
                affected.Add(Start(owner, leaf == 0 ? "reentrant leaf" : "wide leaf " + leaf));

            var releaseStops = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var first = Task.Run(async () =>
            {
                await releaseStops.Task;
                return coordinator.Cancel(root.TaskId, "cancelled fixture branch");
            });
            var duplicate = Task.Run(async () =>
            {
                await releaseStops.Task;
                return coordinator.Cancel(root.TaskId, "cancelled fixture branch");
            });
            releaseStops.SetResult();
            var decisions = await Task.WhenAll(first, duplicate).WaitAsync(timeout.Token);
            await Task.WhenAll(affected.Select(task => finished[task.TaskId].Task)).WaitAsync(timeout.Token);
            Assert.False(await reentrantAdmission.Task.WaitAsync(timeout.Token));

            Assert.Equal(decisions[0], decisions[1]);
            Assert.Equal("cancelled fixture branch", decisions[0].Summary);
            Assert.Equal(affected.Count, notices.Count);
            Assert.Equal(affected.Count, notices.Select(task => task.TaskId).Distinct(StringComparer.Ordinal).Count());
            Assert.All(affected, task =>
            {
                Assert.Equal(1, stopped[task.TaskId]);
                var final = coordinator.GetTask(task.TaskId)!;
                Assert.Equal(DelegatedTaskState.Cancelled, final.State);
                Assert.Equal(task.TaskId == root.TaskId, final.WakeParent);
                Assert.Null(final.PendingApprovalId);
                Assert.NotNull(final.CompletedAt);
            });
            Assert.DoesNotContain(coordinator.ListByParent(branchOwner.ThreadId), task => task.Title == "must never be started");
            Assert.Equal([parent.ThreadId], coordinator.ParentsWithPendingResults());
            Assert.False(stopped.ContainsKey(sibling.TaskId));
            Assert.True(coordinator.GetTask(sibling.TaskId)!.IsActive);
            coordinator.MarkWakeDelivered(root.TaskId);
            Assert.Empty(coordinator.ParentsWithPendingResults());

            // Clean up the unrelated fake runner only after verifying isolation.
            coordinator.Cancel(sibling.TaskId, suppressWake: true);
            await finished[sibling.TaskId].Task.WaitAsync(timeout.Token);
        }

        DelegatedTaskRecord Start(ThreadRecord owner, string title) =>
            coordinator.Start(new(owner, "offline-fixture-run", Path.GetFullPath(Path.GetTempPath()), selection,
                "Synthetic local task only", title, DelegationIsolation.Shared, owner.RuntimeMode, owner.InteractionMode));
    }
}
