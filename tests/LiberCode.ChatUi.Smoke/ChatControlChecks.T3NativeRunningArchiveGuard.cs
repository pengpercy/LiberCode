using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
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
    }
}
