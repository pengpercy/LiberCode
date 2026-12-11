using System.Reflection;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using LiberCode.Controls;
using LiberCode.Core.Integrations;
using LiberCode.Core.Persistence;
using LiberCode.Core.Projects;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Frozen T3 openIssueLink.test.ts:54.
    private static void NativeConversationIssueLink()
    {
        var root = Directory.CreateTempSubdirectory("libercode-conversation-issue-");
        var previousRepo = Environment.GetEnvironmentVariable("GH_REPO");
        var previousHost = Environment.GetEnvironmentVariable("GH_HOST");
        try
        {
            Environment.SetEnvironmentVariable("GH_REPO", null);
            Environment.SetEnvironmentVariable("GH_HOST", null);
            using var store = new SqliteOrchestrationEngine(Path.Combine(root.FullName, "fixture.db"));
            store.WriteSetting("project.location:issue-fixture", root.FullName);
            var one = store.CreateThread("issue-fixture", "Fixture", "Original thread", Selection);
            var two = store.CreateThread("issue-fixture", "Fixture", "Another thread", Selection);
            store.AppendTurn(one.ThreadId, "Read the issue",
                "[Bound issue](https://github.com/owner/repo/issues/1) [Other repo](https://github.com/other/repo/issues/1)", Selection);
            var vm = new MainWindowViewModel(store) { ActiveThread = store.GetThread(one.ThreadId) };
            const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
            var lateDetail = new TaskCompletionSource<(int, string, string)>(TaskCreationOptions.RunContinuationsAsynchronously);
            const string title = "Matching fixture issue";
            const string body = "Matching fixture issue body";
            var expectedArgs = new[] { "issue", "view", "1", "--repo", "github.com/owner/repo", "--json", "number,title,state,body,url" };
            int issueRequests = 0;
            int metadataReads = 0;
            var fake = new GitHubSourceControlService(new ProjectMachine(command: (directory, file, args, _, _, _) =>
            {
                Require(directory == root.FullName, "only the temporary checkout may resolve an issue");
                if (file == "git")
                {
                    Interlocked.Increment(ref metadataReads);
                    if (args.SequenceEqual(["remote", "-v"]))
                        return Task.FromResult((0, """
                            origin https://github.com/owner/repo.git (fetch)
                            origin https://github.com/other/repo.git (push)
                            """, ""));
                    if (args.Take(2).SequenceEqual(["config", "--get-regexp"]))
                        return Task.FromResult((0, "remote.origin.gh-resolved other/repo", ""));
                    return Task.FromResult((1, "", ""));
                }
                Require(file == "gh" && args.SequenceEqual(expectedArgs), "only a pinned fake issue read may execute");
                return Interlocked.Increment(ref issueRequests) == 1
                    ? Task.FromResult((0, $$"""{"number":1,"title":"{{title}}","state":"OPEN","url":"https://github.com/owner/repo/issues/1","body":"{{body}}"}""", ""))
                    : lateDetail.Task;
            }));
            var type = typeof(MainWindowViewModel);
            type.GetField("_inspectorGitHub", hidden)!.SetValue(vm, fake);
            var timeline = new MessagesTimeline { DataContext = vm };
            var inspector = new RightPanelTabs { DataContext = vm, Width = 350 };
            DockPanel.SetDock(inspector, Dock.Right);
            var layout = new DockPanel { Children = { inspector, timeline } };
            var window = new Window { Width = 970, Height = 660, Content = layout, DataContext = vm };
            var opened = new List<Uri>();
            ChatBrowserLink.SetLauncher(window, opened.Add);
            window.Show();
            try
            {
                Pump(290);
                var bound = Link("Bound issue");
                var foreign = Link("Other repo");
                var point = Center(bound, window);
                window.MouseMove(point);
                Pump(660);
                Require(Volatile.Read(ref metadataReads) == 0 && Volatile.Read(ref issueRequests) == 0 && opened.Count == 0,
                    "Rendering and hovering an issue link must not read Git metadata or prefetch the issue.");

                Click(window, foreign);
                Require(opened.Select(uri => uri.AbsoluteUri).SequenceEqual(["https://github.com/other/repo/issues/1"]) &&
                    Volatile.Read(ref issueRequests) == 0,
                    "A CLI workspace override and push URL must not authorize an issue read outside the actual fetch repository.");
                var readsBeforeOverride = Volatile.Read(ref metadataReads);
                Environment.SetEnvironmentVariable("GH_REPO", "github.com/other/repo");
                try { Click(window, bound); }
                finally { Environment.SetEnvironmentVariable("GH_REPO", null); }
                Require(opened.Count == 2 && Volatile.Read(ref issueRequests) == 0 &&
                    Volatile.Read(ref metadataReads) == readsBeforeOverride,
                    "An explicit workspace override leaves the issue on the external link path without an in-app lookup.");
                window.MouseMove(point);
                window.MouseDown(point, MouseButton.Left, RawInputModifiers.Control);
                window.MouseUp(point, MouseButton.Left, RawInputModifiers.Control);
                Pump(100);
                Require(opened.Count == 3 && Volatile.Read(ref issueRequests) == 0 &&
                    Volatile.Read(ref metadataReads) == readsBeforeOverride,
                    "a modified activation keeps existing browser behavior");
                Click(window, bound);
                Require(opened.Count == 3 && vm.ActiveThread?.ThreadId == one.ThreadId && vm.ActiveRightPanelTab == "Issue",
                    "A plain click on a bound issue stays beside the originating thread and skips the browser.");
                Await(() => Volatile.Read(ref issueRequests) == 1, "the in-app lookup is pinned to the bound issue");
                Require(inspector.GetVisualDescendants().OfType<TextBlock>().Any(text =>
                    text.IsEffectivelyVisible && text.Text == "owner/repo"),
                    "the right-side inspector visibly names the issue's bound repository");
                var target = type.GetProperty("ConversationIssueTarget")!.GetValue(vm)!;
                Require(target.GetType().GetProperty("Tracker")?.GetValue(target) as string == "github" &&
                    target.GetType().GetProperty("Scope")?.GetValue(target) as string == "owner/repo" &&
                    target.GetType().GetProperty("Key")?.GetValue(target) as string == "1", "the panel owns the exact tracker, repository and issue key");

                Await(() => inspector.GetVisualDescendants().OfType<TextBlock>().Any(text =>
                        text.IsEffectivelyVisible && text.Text == title) &&
                    inspector.GetVisualDescendants().OfType<TextBlock>().Any(text =>
                        text.IsEffectivelyVisible && text.Text == body),
                    "a matching fake issue response displays its issue title and content in the live right-side panel");
                Require(vm.ActiveThread is { } active && active.ThreadId == one.ThreadId && active.Title == one.Title &&
                    store.GetThread(one.ThreadId)?.Title == one.Title && opened.Count == 3,
                    "viewing issue details never changes the originating conversation identity or title or opens a browser");

                Click(window, Link("Bound issue"));
                Await(() => Volatile.Read(ref issueRequests) == 2,
                    "a separate second fixture issue read is pending before switching conversations");
                Require(!lateDetail.Task.IsCompleted, "the second fixture response has not yet completed");
                vm.ActiveThread = two;
                lateDetail.TrySetResult((0, """{"number":1,"title":"Old fixture issue","state":"OPEN","url":"https://github.com/owner/repo/issues/1","body":"Temporary body"}""", ""));
                Pump(150);
                Require(type.GetProperty("ConversationIssueTarget")!.GetValue(vm) is null &&
                    type.GetProperty("ConversationIssueTitle")!.GetValue(vm) as string != "Old fixture issue" &&
                    vm.ActiveThread?.ThreadId == two.ThreadId, "a delayed detail never updates a different conversation");

                Button Link(string label) => timeline.GetVisualDescendants().OfType<Button>().Single(button =>
                    button.IsEffectivelyVisible && AutomationProperties.GetName(button) == label);
            }
            finally
            {
                lateDetail.TrySetCanceled();
                window.Close();
                type.GetMethod("CloseOrchestration", hidden)!.Invoke(vm, []);
            }
        }
        finally
        {
            Environment.SetEnvironmentVariable("GH_REPO", previousRepo);
            Environment.SetEnvironmentVariable("GH_HOST", previousHost);
            root.Delete(recursive: true);
        }

        static void Await(Func<bool> done, string expectation)
        {
            for (var elapsed = 0; !done() && elapsed < 5000; elapsed += 20) Pump(20);
            Require(done(), expectation);
        }
    }
}
