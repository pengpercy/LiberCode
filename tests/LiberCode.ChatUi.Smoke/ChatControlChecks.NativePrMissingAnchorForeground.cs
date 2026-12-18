using System.Reflection;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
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
    internal static void NativePrMissingAnchorForeground()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string project = "foreground-pr-anchor";
        const string url = "https://github.com/acme/web/pull/42";
        const string anchor = url + "#issuecomment-999";
        const string label = "Reveal the missing comment";
        const string target = "Exact refreshed PR reply.";
        const string draft = "Keep the unsent text.";
        const string initial = """
            [{"number":42,"title":"Exact owned PR","state":"OPEN","url":"https://github.com/acme/web/pull/42",
              "body":"[Reveal the missing comment](https://github.com/acme/web/pull/42#issuecomment-999)",
              "comments":[{"id":"neighbor","body":"Unrelated reply","url":"https://github.com/acme/web/pull/42#issuecomment-998"}]}]
            """;
        const string refreshed = """
            {"number":42,"url":"https://github.com/acme/web/pull/42",
             "comments":[{"id":"neighbor","body":"Unrelated reply","url":"https://github.com/acme/web/pull/42#issuecomment-998"},
                         {"id":"target","body":"Exact refreshed PR reply.","url":"https://github.com/acme/web/pull/42#issuecomment-999"}]}
            """;
        var temp = Directory.CreateTempSubdirectory("libercode-pr-missing-anchor-");
        var ghRepo = Environment.GetEnvironmentVariable("GH_REPO");
        var ghHost = Environment.GetEnvironmentVariable("GH_HOST");
        try
        {
            Environment.SetEnvironmentVariable("GH_REPO", null);
            Environment.SetEnvironmentVariable("GH_HOST", null);
            var checkout = temp.CreateSubdirectory("checkout").FullName;
            var db = Path.Combine(temp.FullName, "fixture.sqlite");
            using var store = new SqliteOrchestrationEngine(db);
            using var observer = SqliteOrchestrationEngine.OpenCurrentSchema(db);
            store.WriteSetting("providers.enableUpdateChecks", "false");
            store.WriteSetting("providers.configured", "[]");
            store.WriteSetting("project.location:" + project, checkout);
            var thread = store.CreateThread(project, "Fixture", "Missing PR anchor", Selection);
            store.WriteComposerDraft(thread.ThreadId, draft);
            var vm = new MainWindowViewModel(store) { ActiveThread = thread };
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
            var initialReads = 0;
            var reads = 0;
            var machine = new ProjectMachine(command: (directory, exe, args, _, _, _) =>
            {
                Require(directory == checkout, "only the dedicated offline PR checkout may be queried");
                if (exe == "git" && args.SequenceEqual(["remote", "-v"]))
                    return Task.FromResult((0, "origin https://github.com/acme/web.git (fetch)", ""));
                if (exe == "git") return Task.FromResult((1, "", ""));
                if (exe == "gh" && args.Take(2).SequenceEqual(["pr", "list"]) &&
                    args.TakeLast(2).SequenceEqual(["--repo", "github.com/acme/web"]))
                {
                    Interlocked.Increment(ref initialReads);
                    return Task.FromResult((0, initial, ""));
                }
                Require(exe == "gh" && args.SequenceEqual(["pr", "view", "42", "--repo", "github.com/acme/web",
                    "--json", "number,url,comments"]), "only the exact PR's targeted offline comment read is allowed");
                Interlocked.Increment(ref reads);
                return Task.FromResult((0, refreshed, ""));
            });
            typeof(MainWindowViewModel).GetField("_inspectorGitHub", hidden)!
                .SetValue(vm, new GitHubSourceControlService(machine));
            var window = new MainWindow { Width = 1330, Height = 810, DataContext = vm };
            var launches = new List<Uri>();
            ChatBrowserLink.SetLauncher(window, launches.Add);
            try
            {
                window.Show();
                window.Activate();
                vm.SelectInspectorTabCommand.Execute("PR");
                var panel = window.FindControl<RightPanelTabs>("Inspector")!;
                var scroll = panel.FindControl<ScrollViewer>("InspectorPullRequestScroll")!;
                Button? link = null;
                WaitFor(() => window.IsActive && vm.ActiveThread?.ThreadId == thread.ThreadId &&
                    Volatile.Read(ref initialReads) > 0 && vm.SelectedPullRequest is { Number: 42 } row && row.Url == url &&
                    row.ThreadLinkAction.Length > 0 && row.Comments.Count == 1 &&
                    row.Comments.All(comment => comment.IssueCommentUrl != anchor) &&
                    (link = scroll.GetVisualDescendants().OfType<Button>().SingleOrDefault(button =>
                        button.IsEffectivelyVisible && button.Classes.Contains("chatWebLink") &&
                        AutomationProperties.GetName(button) == label)) is not null,
                    "the exact owned PR and real same-PR missing-anchor link are mounted");
                var trigger = link!;
                trigger.BringIntoView();
                WaitFor(() => trigger.IsArrangeValid && trigger.Bounds.Width > 0 && trigger.Bounds.Height > 0 &&
                    window.InputHitTest(Center(trigger, window)) is Visual hit &&
                    (trigger == hit || trigger.IsVisualAncestorOf(hit)), "the actual comment link owns its physical pointer target");
                var baseline = Volatile.Read(ref reads);
                var baselineLists = Volatile.Read(ref initialReads);
                Require(baseline == 0, "only the initial PR list loaded before the explicit reveal");
                var activations = 0;
                void HideAfterOwnedClick(object? sender, RoutedEventArgs args)
                {
                    if (!ReferenceEquals(args.Source, trigger)) return;
                    activations++;
                    window.Hide();
                }

                window.AddHandler(Button.ClickEvent, HideAfterOwnedClick, RoutingStrategies.Bubble, handledEventsToo: true);
                try { Click(window, trigger, settleMs: 0); }
                finally { window.RemoveHandler(Button.ClickEvent, HideAfterOwnedClick); }
                Require(activations == 1 && !window.IsVisible && vm.ActiveThread?.ThreadId == thread.ThreadId,
                    "the actual clicked link hid the real main window before deferred work");
                Pump(180);
                Require(Volatile.Read(ref reads) == baseline && Volatile.Read(ref initialReads) == baselineLists && !window.IsVisible &&
                    vm.SelectedPullRequest?.Comments.All(comment => comment.IssueCommentUrl != anchor) == true,
                    "the same owned pending comment has not requested a refresh or appeared while hidden");
                Console.WriteLine("W1113 native preflight: physical missing PR anchor click hid the owned window with zero extra reads.");
                window.Show();
                window.Activate();
                WaitFor(() => window.IsVisible && window.IsActive && vm.ActiveThread?.ThreadId == thread.ThreadId &&
                    vm.SelectedPullRequest is { Number: 42, Url: url },
                    "the actual hidden window became visible and active again with the same exact PR");
                Console.WriteLine("W1113 native foreground: the same owned PR window is visible and active again.");
                WaitFor(() => Volatile.Read(ref reads) >= baseline + 1,
                    "W1113 red: foregrounding the same PR must request exactly one missing-anchor refresh.");
                WaitFor(() => vm.SelectedPullRequest is { Number: 42 } current && current.Url == url &&
                    current.Comments.Any(comment => comment.IssueCommentUrl == anchor && comment.Body == target),
                    "the authorized reply is merged only into its exact selected PR");
                WaitFor(() => scroll.GetVisualDescendants().OfType<MarkdownBody>().Any(body =>
                        body.IsEffectivelyVisible && body.SourceText == target),
                    "the exact selected tab projects the new reply into its real viewport");
                WaitFor(() => scroll.GetVisualDescendants().OfType<MarkdownBody>().Any(body =>
                        body.IsEffectivelyVisible && body.IsFocused && body.SourceText == target),
                    "the exact refreshed comment becomes the actual focused PR activity target");
                window.Hide();
                Pump(100);
                window.Show();
                window.Activate();
                Pump(180);
                Require(Volatile.Read(ref reads) == baseline + 1 && Volatile.Read(ref initialReads) == baselineLists &&
                    launches.Count == 0 &&
                    vm.ActiveThread?.ThreadId == thread.ThreadId && observer.ReadComposerDraft(thread.ThreadId) == draft &&
                    observer.GetThread(thread.ThreadId)!.Turns.Count == 0 && observer.ReadComposerQueue().Count == 0,
                    "the intent is consumed once without browser fallback, navigation, draft write, queued work or replay");
                Console.WriteLine("W1113 native PR anchor: hidden zero reads, same-owner foreground exactly one and exact reply focus.");
            }
            finally
            {
                window.Close();
                typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
            }
        }
        finally
        {
            Environment.SetEnvironmentVariable("GH_REPO", ghRepo);
            Environment.SetEnvironmentVariable("GH_HOST", ghHost);
            temp.Delete(recursive: true);
        }
    }
}
