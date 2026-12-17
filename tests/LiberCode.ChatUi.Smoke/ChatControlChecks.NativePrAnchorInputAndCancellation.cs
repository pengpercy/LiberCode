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
    internal static void NativePrAnchorInputAndCancellation()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string project = "foreground-pr-anchor";
        const string url = "https://github.com/acme/web/pull/42";
        const string draft = "Keep the unsent text.";
        const string initial = """
            [{"number":42,"title":"Exact owned PR","state":"OPEN","url":"https://github.com/acme/web/pull/42",
              "body":"[Input case](https://github.com/acme/web/pull/42#issuecomment-999) [Hide case](https://github.com/acme/web/pull/42#issuecomment-1000) [Switch case](https://github.com/acme/web/pull/42#issuecomment-1001)",
              "comments":[]}]
            """;
        static string ReplyText(int number) => $"Refreshed reply {number}.";
        static string Response(int number) => System.Text.Json.JsonSerializer.Serialize(new
        {
            number = 42, url,
            comments = new[] { new { id = $"reply-{number}", body = ReplyText(number), url = url + $"#issuecomment-{number}" } }
        });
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
            var peer = store.CreateThread(project, "Fixture", "Other PR anchor visit", Selection);
            store.WriteComposerDraft(thread.ThreadId, draft);
            var vm = new MainWindowViewModel(store) { ActiveThread = thread };
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
            var initialReads = 0;
            var reads = 0;
            var phases = Enumerable.Range(999, 3).Select(_ =>
                new TaskCompletionSource<(int, string, string)>(TaskCreationOptions.RunContinuationsAsynchronously)).ToArray();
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
                var phase = Interlocked.Increment(ref reads) - 1;
                Require(phase < phases.Length, "only three targeted fixture reads can start");
                // Deliberately release the fake response even if its consumer canceled; no stale result may rebind.
                return phases[phase].Task;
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
                var editor = window.FindControl<Composer>("ChatComposer")!.FindControl<TextBox>("MessageInput")!;
                WaitFor(() => window.IsActive && vm.ActiveThread?.ThreadId == thread.ThreadId &&
                    Volatile.Read(ref initialReads) > 0 && vm.SelectedPullRequest is { Number: 42 } row && row.Url == url &&
                    row.ThreadLinkAction.Length > 0 && row.Comments.Count == 0,
                    "the exact owned PR starts with all three fixture comment links missing");
                var oldRow = vm.SelectedPullRequest!;
                void ClickLink(string label, int count)
                {
                    Button? link = null;
                    WaitFor(() => (link = scroll.GetVisualDescendants().OfType<Button>().SingleOrDefault(button =>
                        button.IsEffectivelyVisible && button.Classes.Contains("chatWebLink") &&
                        AutomationProperties.GetName(button) == label)) is not null, "the exact rendered anchor is present");
                    Press(link!);
                    WaitFor(() => Volatile.Read(ref reads) == count, "only the exact requested PR comment read is in flight");
                }
                bool ReplyFocused(int number) => scroll.GetVisualDescendants().OfType<MarkdownBody>()
                    .Any(body => body.IsEffectivelyVisible && body.IsFocused && body.SourceText == ReplyText(number));
                bool OldRowContains(int number) => oldRow.Comments.Any(comment => comment.IssueCommentUrl == url + $"#issuecomment-{number}");
                void Press(Control control)
                {
                    control.BringIntoView();
                    Point at = default;
                    WaitFor(() => control.IsArrangeValid && control.IsEffectivelyVisible && control.IsEffectivelyEnabled &&
                        control.Bounds.Width > 0 && control.Bounds.Height > 0 &&
                        window.InputHitTest(at = Center(control, window)) is Visual hit &&
                        (hit == control || control.IsVisualAncestorOf(hit)), "actual control owns the physical pointer target");
                    window.MouseMove(at);
                    window.MouseDown(at, MouseButton.Left);
                    window.MouseUp(at, MouseButton.Left);
                }

                ClickLink("Input case", 1);
                Press(editor);
                WaitFor(() => editor.IsFocused && editor.Text == draft, "a real newer Composer click owns input focus");
                window.KeyTextInput("x");
                WaitFor(() => editor.IsFocused && editor.Text is { } current && current != draft && current.Contains('x'),
                    "real newer text input reaches the foreground Composer");
                var localDraft = editor.Text;
                phases[0].TrySetResult((0, Response(999), ""));
                Pump(200);
                Require(editor.IsFocused && editor.Text == localDraft && !ReplyFocused(999),
                    "W1113 v2: a completed stale reveal must not steal focus from newer physical input.");

                ClickLink("Hide case", 2);
                window.Hide();
                Require(!window.IsVisible, "second hide occurs while the targeted read is held");
                phases[1].TrySetResult((0, Response(1000), ""));
                Pump(140);
                Require(!OldRowContains(1000) && !ReplyFocused(1000),
                    "an in-flight result cannot bind or focus while the main window is hidden");
                window.Show();
                window.Activate();
                WaitFor(() => window.IsVisible && window.IsActive, "the same main window has genuinely reopened");
                Pump(140);
                Require(Volatile.Read(ref reads) == 2 && !ReplyFocused(1000),
                    "reopening does not replay a second-hide cancellation");

                ClickLink("Switch case", 3);
                vm.SelectThreadCommand.Execute(peer);
                WaitFor(() => vm.ActiveThread?.ThreadId == peer.ThreadId && vm.ActiveThread.ThreadId != thread.ThreadId,
                    "the existing conversation command mounts a newer visit in the same checkout");
                phases[2].TrySetResult((0, Response(1001), ""));
                Pump(180);
                Require(Volatile.Read(ref reads) == 3 && !OldRowContains(1001) && !ReplyFocused(1001) &&
                    vm.ActiveThread?.ThreadId == peer.ThreadId && launches.Count == 0 &&
                    observer.GetThread(thread.ThreadId)!.Turns.Count == 0 && observer.GetThread(peer.ThreadId)!.Turns.Count == 0 &&
                    observer.ReadComposerQueue().Count == 0,
                    "a newer conversation visit retires the old request without rebinding, launch, send or replay");
                Console.WriteLine("W1113 native stale PR anchor: real newer input retains focus; second hide and owner switch cancel replay.");
            }
            finally
            {
                foreach (var phase in phases) phase.TrySetResult((1, "", "fixture cleanup"));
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
