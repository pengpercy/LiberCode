using System.Reflection;
using LiberCode.Core.Integrations;
using LiberCode.Core.Persistence;
using LiberCode.Core.Projects;
using LiberCode.ViewModels;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void T3OfflinePullRequestHistory()
    {
        SameWindowPullRequestScope();
        var folder = Directory.CreateTempSubdirectory("libercode-offline-pr-");
        try
        {
            var db = Path.Combine(folder.FullName, "workspace.sqlite");
            var one = folder.CreateSubdirectory("one").FullName;
            var two = folder.CreateSubdirectory("two").FullName;
            using (var store = new SqliteOrchestrationEngine(db))
            {
                var first = store.CreateThread("one", "First", "First PR history", Selection);
                var second = store.CreateThread("two", "Second", "Second PR history", Selection);
                store.WriteSetting("project.location:one", one);
                store.WriteSetting("project.location:two", two);
                CheckInspector(store, first, one, "first", 11, offline: false, expected: 11);
                CheckInspector(store, second, two, "second", 22, offline: false, expected: 22);
            }

            using var reopened = new SqliteOrchestrationEngine(db);
            var firstSaved = reopened.ListThreads().Single(item => item.ProjectId == "one");
            var secondSaved = reopened.ListThreads().Single(item => item.ProjectId == "two");
            CheckInspector(reopened, firstSaved, one, "first", 11, offline: true, expected: 11);
            CheckInspector(reopened, secondSaved, two, "second", 22, offline: true, expected: 22);
            CheckInspector(reopened, firstSaved, one, "renamed", 11, offline: true, expected: null);

            reopened.DeleteProject("one");
            var readded = reopened.CreateThread("one", "First", "Fresh project", Selection);
            reopened.WriteSetting("project.location:one", one);
            CheckInspector(reopened, readded, one, "first", 11, offline: true, expected: null);
            CheckInspector(reopened, secondSaved, two, "second", 22, offline: true, expected: 22);
        }
        finally { folder.Delete(recursive: true); }
    }

    private static void SameWindowPullRequestScope()
    {
        var root = Directory.CreateTempSubdirectory("libercode-pr-window-scope-");
        try
        {
            using var store = new SqliteOrchestrationEngine(Path.Combine(root.FullName, "fixture.db"));
            var firstPath = root.CreateSubdirectory("first").FullName;
            var secondPath = root.CreateSubdirectory("second").FullName;
            store.WriteSetting("project.location:pr-a", firstPath);
            store.WriteSetting("project.location:pr-b", secondPath);
            var first = store.CreateThread("pr-a", "First", "First", Selection);
            var second = store.CreateThread("pr-b", "Second", "Second", Selection);
            var vm = new MainWindowViewModel(store) { ActiveThread = first };
            const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
            var type = typeof(MainWindowViewModel);
            var delayedFirst = new TaskCompletionSource<(int, string, string)>(TaskCreationOptions.RunContinuationsAsynchronously);
            var delayedSecond = new TaskCompletionSource<(int, string, string)>(TaskCreationOptions.RunContinuationsAsynchronously);
            int firstRequests = 0, secondRequests = 0;
            var fake = new GitHubSourceControlService(new ProjectMachine("fixture", (directory, exe, args, _, _, _) =>
            {
                var isFirst = directory == firstPath;
                Require(isFirst || directory == secondPath, "only isolated project directories are routed");
                var repo = isFirst ? "one" : "two";
                if (exe == "git" && args[0] == "remote")
                    return Task.FromResult((0, $"origin https://github.com/owner/{repo}.git (fetch)", ""));
                if (exe == "git") return Task.FromResult((1, "", ""));
                Require(exe == "gh" && args.Take(2).SequenceEqual(["pr", "list"]), "the fixture runs no real commands");
                if (isFirst)
                    return Interlocked.Increment(ref firstRequests) == 1
                        ? Task.FromResult(Reply("one", 11)) : delayedFirst.Task;
                Interlocked.Increment(ref secondRequests);
                return delayedSecond.Task;
            }));
            type.GetField("_inspectorGitHub", hidden)!.SetValue(vm, fake);
            try
            {
                vm.SelectInspectorTabCommand.Execute("PR");
                Await(() => vm.SelectedPullRequest?.Number == 11, "the first project's live detail is initially displayed");
                var previousSelection = vm.SelectedPullRequest!;
                var version = (int)type.GetField("_workspaceRequest", hidden)!.GetValue(vm)!;
                var oldRequest = (Task)type.GetMethod("LoadRichGitHubInspectorAsync", hidden)!
                    .Invoke(vm, [firstPath, "PR", version])!;
                Await(() => Volatile.Read(ref firstRequests) == 2, "an older first-project refresh is in flight");

                vm.ActiveThread = second;
                Require(vm.SelectedPullRequest is null && vm.InspectorRecentPullRequests.Count == 0,
                    "Switching projects clears old pull request details and summary rows before the new response.");
                Await(() => Volatile.Read(ref secondRequests) == 1, "the second project started its own lookup");
                vm.SelectPullRequestCommand.Execute(previousSelection);
                Require(vm.SelectedPullRequest is null, "a command from a detached old row cannot reselect the first project");

                delayedFirst.TrySetResult(Reply("one", 33));
                Await(() => oldRequest.IsCompleted, "the old project reply finished without blocking dispatcher work");
                oldRequest.GetAwaiter().GetResult();
                Pump(60);
                Require(vm.SelectedPullRequest is null && vm.InspectorRecentPullRequests.Count == 0,
                    "the late response cannot show a pull request from the previous project");

                delayedSecond.TrySetResult(Reply("two", 22));
                Await(() => vm.SelectedPullRequest?.Number == 22, "the second project alone may publish details");
                Require(vm.InspectorRecentPullRequests.Single().Number == 22,
                    "the second project's list and detail are from the same scope");
            }
            finally
            {
                delayedFirst.TrySetResult(Reply("one", 33));
                delayedSecond.TrySetResult(Reply("two", 22));
                type.GetMethod("CloseOrchestration", hidden)!.Invoke(vm, []);
            }
        }
        finally { root.Delete(recursive: true); }

        static (int, string, string) Reply(string repo, int number) => (0,
            $$"""[{"number":{{number}},"title":"PR {{number}}","state":"OPEN","url":"https://github.com/owner/{{repo}}/pull/{{number}}","body":"Live details"}]""", "");
        static void Await(Func<bool> done, string expectation)
        {
            for (var elapsed = 0; !done() && elapsed < 5000; elapsed += 20) Pump(20);
            Require(done(), expectation);
        }
    }

    private static void CheckInspector(SqliteOrchestrationEngine store, LiberCode.Contracts.ThreadRecord thread, string directory,
        string repo, int number, bool offline, int? expected)
    {
        var workspace = new MainWindowViewModel(store, staticPreview: false) { ActiveThread = thread };
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        var type = typeof(MainWindowViewModel);
        try
        {
            var fake = new GitHubSourceControlService(new ProjectMachine("fixture", (_, exe, args, _, _, _) =>
            {
                if (exe == "git" && args[0] == "remote")
                    return Task.FromResult((0, $"origin https://github.com/owner/{repo}.git (fetch)", ""));
                if (exe == "git") return Task.FromResult((1, "", ""));
                Require(exe == "gh" && args.Take(2).SequenceEqual(["pr", "list"]), "only a fake read-only PR list is used");
                if (offline) throw new OperationCanceledException("fixture timeout, no external request");
                var json = $$"""[{"number":{{number}},"title":"PR {{number}}","state":"OPEN","url":"https://github.com/owner/{{repo}}/pull/{{number}}","body":"not part of offline list"}]""";
                return Task.FromResult((0, json, ""));
            }));
            type.GetField("_inspectorGitHub", hidden)!.SetValue(workspace, fake);
            var request = (int)type.GetField("_workspaceRequest", hidden)!.GetValue(workspace)!;
            var operation = (Task)type.GetMethod("LoadRichGitHubInspectorAsync", hidden)!
                .Invoke(workspace, [directory, "PR", request])!;
            operation.GetAwaiter().GetResult();
            Pump(50);
            if (expected is { } id)
            {
                var snapshot = workspace.InspectorRecentPullRequests.SingleOrDefault();
                Require(snapshot is not null && snapshot.Number == id && snapshot.Model.Title == $"PR {id}",
                    "the inspector shows the expected PR list even after a process restart and offline lookup");
                if (offline)
                {
                    workspace.SelectPullRequestCommand.Execute(snapshot);
                    Require(string.IsNullOrEmpty(snapshot!.Model.Body) && workspace.SelectedPullRequest is null,
                        "offline rows are labeled summaries, not live detail or retained comments");
                }
            }
            else
                Require(workspace.InspectorRecentPullRequests.Count == 0,
                    "cleared project and changed repository cannot reuse the old cached view");
        }
        finally { type.GetMethod("CloseOrchestration", hidden)!.Invoke(workspace, []); }
    }
}
