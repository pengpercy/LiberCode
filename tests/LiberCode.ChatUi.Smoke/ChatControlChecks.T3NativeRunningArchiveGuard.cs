using System.Reflection;
using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void T3NativeRunningArchiveGuard()
    {
        var seed = new InMemoryOrchestrationEngine();
        var stale = seed.CreateThread("archive-fixture", "Fixture project", "Synthetic provider run", Selection);
        var sibling = seed.CreateThread(stale.ProjectId, stale.ProjectName, "Synthetic completed thread", Selection)
            with { Status = ThreadStatus.Completed };
        var live = stale with { Status = ThreadStatus.Running };
        var store = new InMemoryOrchestrationEngine([live, sibling]);
        var workspace = new MainWindowViewModel(store, staticPreview: true) { ActiveThread = live };

        workspace.RemoveThreads([live], archive: true);
        Require(workspace.ActiveThread?.ThreadId == live.ThreadId,
            "archiving a running thread must not clear the active conversation");

        workspace.RemoveThreads([stale, sibling], archive: true);
        Require(workspace.ActiveThread?.ThreadId == live.ThreadId,
            "a stale confirmation snapshot must not archive a now-running thread");
        Require(workspace.RecentThreads.All(row => row.Thread.ThreadId != sibling.ThreadId),
            "a completed sibling can still be archived in the same batch");

        var index = workspace.Threads.ToList().FindIndex(thread => thread.ThreadId == live.ThreadId);
        Require(index >= 0, "the running thread is retained");
        var ended = live with { Status = ThreadStatus.Completed };
        workspace.Threads[index] = ended;
        workspace.ActiveThread = ended;
        workspace.RemoveThreads([live], archive: true);
        Require(workspace.ActiveThread?.ThreadId != ended.ThreadId,
            "a stale running row must not block archiving a thread that is now completed");
        VerifyDurableArchiveWaitsForDelegatedChild();
    }

    private static void VerifyDurableArchiveWaitsForDelegatedChild()
    {
        var fixture = Directory.CreateTempSubdirectory("libercode-archive-active-child-");
        try
        {
            var database = Path.Combine(fixture.FullName, "workspace.db");
            using var store = new SqliteOrchestrationEngine(database);
            var parent = store.CreateThread("archive", "Fixture", "Idle parent", Selection);
            var child = store.CreateThread("archive", "Fixture", "Delegated child", Selection);
            var peer = store.CreateThread("archive", "Fixture", "Unrelated peer", Selection);
            var workspace = new MainWindowViewModel(store, staticPreview: false) { ActiveThread = parent };
            const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
            var type = typeof(MainWindowViewModel);
            var coordinator = (DelegationCoordinator)type.GetField("_delegations", hidden)!.GetValue(workspace)!;
            var save = typeof(DelegationCoordinator).GetMethod("Save", hidden)!;
            var childRecord = new DelegatedTaskRecord("fixture-child", parent.ThreadId, child.ThreadId, "Delegated fixture",
                Selection, DelegationIsolation.Shared, null, DelegatedTaskState.Running, null,
                DateTimeOffset.UnixEpoch, null);
            try
            {
                // Store the local coordinator's current child state without
                // launching a provider session; the parent itself stays idle.
                save.Invoke(coordinator, [childRecord, false]);
                workspace.RemoveThreads([parent, peer], archive: true);
                var persisted = store.ReadThreadUiStates();
                Require(workspace.ActiveThread?.ThreadId == parent.ThreadId &&
                    (!persisted.TryGetValue(parent.ThreadId, out var parentState) || !parentState.IsArchived),
                    "archiving an idle parent with an active delegated child must not persist an archive or close its conversation");
                Require(persisted.TryGetValue(peer.ThreadId, out var peerState) && peerState.IsArchived,
                    "an unrelated thread can still be archived in the same batch");
                Require(coordinator.GetTask(childRecord.TaskId) == childRecord, "a rejected archive does not cancel the child");

                save.Invoke(coordinator, [childRecord with
                {
                    State = DelegatedTaskState.Completed,
                    CompletedAt = DateTimeOffset.UnixEpoch.AddSeconds(1)
                }, true]);
                workspace.RemoveThreads([parent], archive: true);
                using var reopened = new SqliteOrchestrationEngine(database);
                Require(reopened.ReadThreadUiStates().TryGetValue(parent.ThreadId, out var archived) && archived.IsArchived,
                    "the same idle parent can be durably archived after its child completes");
                Require(reopened.GetThread(child.ThreadId) is not null &&
                    ((IReadOnlyList<DelegatedTaskRecord>)typeof(SqliteOrchestrationEngine).GetMethod("ReadDelegatedTasks", hidden)!
                        .Invoke(reopened, [])!).Any(task => task.TaskId == childRecord.TaskId &&
                        task.State == DelegatedTaskState.Completed),
                    "archiving the parent after completion retains the child's stored history");
            }
            finally { type.GetMethod("CloseOrchestration", hidden)!.Invoke(workspace, []); }
        }
        finally { fixture.Delete(recursive: true); }
    }
}
