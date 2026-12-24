using System.Reflection;
using System.Text.Json;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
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
    // Frozen pullRequestMarkdown.test.ts:304, native whole-description
    // inert video label + web reference only; no video playback, browser or link activation.
    internal static void NativePrWebReference()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string project = "native-pr-web-reference";
        const string recording = "https://github.com/user-attachments/assets/2f8c1a90-1b2c-4d5e-8f90-abcdef123456";
        const string exact = "See [the docs][guide].\n\n" + recording + "\n\n[guide]: https://example.com/docs";
        const string other = "Other [the peer][guide].\n\n[guide]: https://example.org/peer\n\n" +
            "[local][file] [unsafe][bad]\n\n[file]: /local/private.txt\n\n[bad]: javascript:alert(1)";
        const string firstUrl = "https://github.com/acme/web/pull/7";
        const string secondUrl = "https://github.com/acme/web/pull/8";
        var raw = JsonSerializer.Serialize(new[]
        {
            new { number = 7, title = "Exact offline PR seven", state = "OPEN", url = firstUrl, body = exact },
            new { number = 8, title = "Exact offline PR eight", state = "OPEN", url = secondUrl, body = other }
        });
        var root = Directory.CreateTempSubdirectory("libercode-pr-web-reference-");
        try
        {
            var database = Path.Combine(root.FullName, "fixture.db");
            using var store = new SqliteOrchestrationEngine(database);
            using var observer = SqliteOrchestrationEngine.OpenCurrentSchema(database);
            var checkout = root.CreateSubdirectory("web").FullName;
            store.WriteSetting("project.location:" + project, checkout);
            store.WriteSetting("providers.enableUpdateChecks", "false");
            store.WriteSetting("providers.configured", "[]");
            var owner = store.CreateThread(project, "Fixture", "Own PR description", Selection);
            store.WriteComposerDraft(owner.ThreadId, "Keep this local draft.");
            Require(Environment.GetEnvironmentVariable("GIT_ALLOW_PROTOCOL") == "" &&
                Environment.GetEnvironmentVariable("LIBERCODE_DISABLE_APP_UPDATES") == "1" &&
                Environment.GetEnvironmentVariable("LIBERCODE_DISABLE_BACKGROUND_APP_UPDATES") == "1" &&
                new[] { "GH_TOKEN", "GITHUB_TOKEN", "OPENAI_API_KEY", "ANTHROPIC_API_KEY" }
                    .All(key => Environment.GetEnvironmentVariable(key) is null),
                "offline synthetic fixture forbids configured credentials, updates and Git transports");

            var vm = new MainWindowViewModel(store) { ActiveThread = owner };
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
            Require(vm.Providers.Count == 0, "no configured providers can execute");
            var reads = 0;
            var machine = new ProjectMachine("fixture", (directory, exe, args, _, _, _) =>
            {
                Require(directory == checkout, "only exact private fixture checkout is observable");
                if (exe == "git" && args.SequenceEqual(["remote", "-v"]))
                    return Task.FromResult((0, "origin https://github.com/acme/web.git (fetch)", ""));
                if (exe == "git") return Task.FromResult((1, "", ""));
                Require(exe == "gh" && args.Take(2).SequenceEqual(["pr", "list"]) &&
                    args.TakeLast(2).SequenceEqual(["--repo", "github.com/acme/web"]),
                    "the offline adapter accepts only the existing exact local list observation");
                Interlocked.Increment(ref reads);
                return Task.FromResult((0, raw, ""));
            });
            typeof(MainWindowViewModel).GetField("_inspectorGitHub", hidden)!.SetValue(vm, new GitHubSourceControlService(machine));
            var panel = new RightPanelTabs { DataContext = vm };
            var window = new Window { Width = 950, Height = 930, Content = panel };
            var launches = 0;
            ChatBrowserLink.SetLauncher(window, _ => Interlocked.Increment(ref launches));
            try
            {
                window.Show(); window.Activate();
                vm.SelectInspectorTabCommand.Execute("PR");
                WaitFor(() => Volatile.Read(ref reads) > 0 && vm.IsRightPanelOpen && vm.IsPullRequestTab &&
                    vm.InspectorRecentPullRequests.Count == 2 &&
                    vm.InspectorRecentPullRequests.Any(row => row.Number == 7 && row.Url == firstUrl && row.Model.Body == exact) &&
                    vm.InspectorRecentPullRequests.Any(row => row.Number == 8 && row.Url == secondUrl && row.Model.Body == other),
                    "real selected repository list has the two exact synthetic canonical PR bodies");
                var first = vm.InspectorRecentPullRequests.Single(row => row.Number == 7);
                var second = vm.InspectorRecentPullRequests.Single(row => row.Number == 8);
                Select(first);
                var firstBody = Description(first);
                WaitFor(() => Links(firstBody).Any(b => ToolTip.GetTip(b) as string == recording),
                    "existing native PR Summary already shows the original video URL as a plain web link");
                var readCount = Volatile.Read(ref reads);
                Require(firstBody.SourceText == exact && first.Model.Body == exact && Immutable(),
                    "exact original selected PR body and ordinary local draft remain unchanged, no launcher requests");
                Console.WriteLine("native PR web reference preflight: exact selected local PR Summary body and existing inert recording URL control mounted, no browser or draft mutation");
                for (var i = 0; i < 15 && !HasLink(firstBody, "the docs", "https://example.com/docs"); i++) Pump(30);
                if (!HasLink(firstBody, "the docs", "https://example.com/docs"))
                    Console.WriteLine("native PR web reference old outcome: existing Summary lacks the reference-label web link control");
                Require(HasLink(firstBody, "the docs", "https://example.com/docs"),
                    "native PR web reference red: exact selected PR Summary must resolve its ordinary docs reference to the exact HTTP(S) link control");
                Require(Links(firstBody).Any(b => ToolTip.GetTip(b) as string == recording) &&
                    !firstBody.GetVisualDescendants().OfType<InlineFileChip>().Any(b => b.IsEffectivelyVisible),
                    "reference resolution preserves the existing recording label without adding file navigation");

                Select(second);
                var secondBody = Description(second);
                WaitFor(() => HasLink(secondBody, "the peer", "https://example.org/peer") &&
                    !HasLink(secondBody, "the docs", "https://example.com/docs"),
                    "exact other selected PR has only its own full-document reference scope");
                Require(!Links(secondBody).Any(b => AutomationProperties.GetName(b) is "local" or "unsafe") &&
                    !secondBody.GetVisualDescendants().OfType<InlineFileChip>().Any(b => b.IsEffectivelyVisible) &&
                    !Links(secondBody).Any(b => (ToolTip.GetTip(b) as string)?.Contains("local/private", StringComparison.Ordinal) == true),
                    "relative and unsafe reference declarations remain inert and cannot authorize a new file action");
                Select(first);
                var returned = Description(first);
                WaitFor(() => HasLink(returned, "the docs", "https://example.com/docs") &&
                    !HasLink(returned, "the peer", "https://example.org/peer"),
                    "returning to the original local PR re-observes only its own exact reference destination");
                Require(first.Model.Body == exact && second.Model.Body == other && Immutable() &&
                    Volatile.Read(ref reads) == readCount,
                    "reference presentation and selection never write source or drafts, issue a launch or fetch extra data");
                Console.WriteLine("native PR web reference accepted: exact docs-label URI control and original recording label; peer history and unsafe references isolated, no browser activation");

                bool Immutable() => vm.ActiveThread?.ThreadId == owner.ThreadId && Volatile.Read(ref launches) == 0 &&
                    observer.ReadComposerDraft(owner.ThreadId) == "Keep this local draft." &&
                    observer.GetThread(owner.ThreadId)!.Turns.Count == 0 && observer.ReadComposerQueue().Count == 0 &&
                    observer.FindLocalPullRequestThreadIds(firstUrl, project).Count == 0 &&
                    observer.FindLocalPullRequestThreadIds(secondUrl, project).Count == 0;
                static Button[] Links(MarkdownBody markdown) => markdown.GetVisualDescendants().OfType<Button>()
                    .Where(button => button.IsEffectivelyVisible && button.Bounds.Height > 0 && button.Classes.Contains("chatWebLink")).ToArray();
                static bool HasLink(MarkdownBody markdown, string label, string uri) => Links(markdown).Any(button =>
                    AutomationProperties.GetName(button) == label && ToolTip.GetTip(button) as string == uri);
                MarkdownBody Description(PullRequestItemViewModel row)
                {
                    if (!vm.IsPrDescriptionExpanded)
                    {
                        var expand = panel.GetVisualDescendants().OfType<Button>().Single(button => button.IsEffectivelyVisible &&
                            ReferenceEquals(button.Command, vm.TogglePrDescriptionExpandedCommand));
                        Press(expand);
                    }
                    MarkdownBody? body = null;
                    WaitFor(() => ReferenceEquals(vm.SelectedPullRequest, row) && vm.IsPrSummarySubTab &&
                        (body = panel.GetVisualDescendants().OfType<MarkdownBody>().SingleOrDefault(candidate =>
                            candidate.IsAttachedToVisualTree() && candidate.IsEffectivelyVisible &&
                            ReferenceEquals(candidate.PullRequestDescription, row.Model) &&
                            candidate.SourceText == row.Model.Body)) is { Bounds: { Height: > 0 } },
                        "actual selected native PR Summary owns the exact original description source");
                    return body!;
                }
                void Select(PullRequestItemViewModel value)
                {
                    if (ReferenceEquals(vm.SelectedPullRequest, value)) return;
                    if (vm.SelectedPullRequest is not null)
                    {
                        var back = panel.GetVisualDescendants().OfType<Button>().Single(button => button.IsEffectivelyVisible &&
                            ReferenceEquals(button.Command, vm.BackToPullRequestListCommand));
                        Press(back);
                        WaitFor(() => vm.SelectedPullRequest is null && vm.IsPullRequestListVisible, "native Back restores local loaded list");
                    }
                    Button? row = null;
                    WaitFor(() => (row = panel.GetVisualDescendants().OfType<Button>().SingleOrDefault(button =>
                        button.IsEffectivelyVisible && ReferenceEquals(button.Command, vm.SelectPullRequestCommand) &&
                        ReferenceEquals(button.CommandParameter, value))) is not null, "native list mounts exact PR row");
                    Press(row!);
                    WaitFor(() => ReferenceEquals(vm.SelectedPullRequest, value), "physical selection owns exact requested PR row");
                }
                void Press(Control target)
                {
                    target.BringIntoView();
                    Point point = default;
                    WaitFor(() => target.IsEffectivelyVisible && target.IsEffectivelyEnabled && target.IsArrangeValid &&
                        target.Bounds.Width > 0 && target.Bounds.Height > 0 &&
                        window.InputHitTest(point = Center(target, window)) is Visual hit &&
                        (hit == target || target.IsVisualAncestorOf(hit)),
                        "only actual PR navigational control owns physical pointer hit");
                    window.MouseMove(point); window.MouseDown(point, MouseButton.Left); window.MouseUp(point, MouseButton.Left); Pump(80);
                }
            }
            finally
            {
                window.Close();
                typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, []);
            }
        }
        finally { root.Delete(recursive: true); }
    }
}
