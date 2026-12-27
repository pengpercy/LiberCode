using System.Reflection;
using System.Text.Json;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using LiberCode.Controls;
using LiberCode.Core.Integrations;
using LiberCode.Core.Persistence;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Projects;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Exact frozen leading comment plus native disclosure, in a real selected loaded Summary.
    internal static void NativePrSummaryLeadingComment()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string project = "native-pr-summary-leading-comment";
        const string comment = "<!-- generated bot metadata -->";
        const string exact = comment + "\n<details>\n<summary>Walkthrough</summary>\n\n## Changes\n\nText\n\n</details>";
        const string other = "```text\n<!-- fenced marker -->\n```\n\nInline <!-- literal marker --> after.\n\n<!-- later ambiguous marker -->";
        const string firstUrl = "https://github.com/acme/web/pull/7";
        const string secondUrl = "https://github.com/acme/web/pull/8";
        var raw = JsonSerializer.Serialize(new[]
        {
            new { number = 7, title = "Exact offline PR seven", state = "OPEN", url = firstUrl, body = exact },
            new { number = 8, title = "Exact offline PR eight", state = "OPEN", url = secondUrl, body = other }
        });
        var root = Directory.CreateTempSubdirectory("libercode-pr-summary-footnote-boundaries-");
        try
        {
            var database = Path.Combine(root.FullName, "fixture.db");
            using var store = new SqliteOrchestrationEngine(database);
            using var observer = SqliteOrchestrationEngine.OpenCurrentSchema(database);
            var checkout = root.CreateSubdirectory("web").FullName;
            store.WriteSetting("project.location:" + project, checkout);
            store.WriteSetting("providers.enableUpdateChecks", "false");
            store.WriteSetting("providers.configured", "[]");
            var owner = store.CreateThread(project, "Fixture", "Own PR comment presentation", Selection);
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
            var window = new Window { Width = 950, Height = 670, Content = panel };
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
                WaitFor(() => Toggle(firstBody) is not null, "actual frozen native disclosure is mounted");
                var disclosure = Toggle(firstBody)!;
                var occurrence = (TranscriptMarkdown.Disclosure)disclosure.GetType().GetProperty("Occurrence")!.GetValue(disclosure)!;
                Require(occurrence.SourceOffset == exact.IndexOf("<details>", StringComparison.Ordinal) &&
                    occurrence.End == exact.Length && exact[occurrence.Body].Contains("## Changes", StringComparison.Ordinal) &&
                    occurrence.Summary == "Walkthrough" && firstBody.SourceText == exact &&
                    ReferenceEquals(firstBody.PullRequestDescription, first.Model) &&
                    first.Model.Body == exact && disclosure.IsChecked != true,
                    "existing native disclosure retains original UTF16 source ranges and exact label");
                var readCount = Volatile.Read(ref reads);
                Require(Immutable(), "exact loaded model and independent durable state before physical disclosure");
                Console.WriteLine("Native PR leading comment preflight: exact loaded original UTF16 source and real native disclosure.");

                Press(disclosure);
                WaitFor(() => disclosure.IsChecked == true &&
                    Has(firstBody, "Changes") && Has(firstBody, "Text"),
                    "physical native disclosure mounts frozen heading and body");
                Require(firstBody.SourceText == exact && first.Model.Body == exact && Immutable() &&
                    Volatile.Read(ref reads) == readCount, "physical expansion never changes raw source or durable state");
                var commentVisible = Has(firstBody, "generated bot metadata");
                if (commentVisible)
                    Console.WriteLine("Native PR leading comment old outcome: actual loaded Summary exposes the metadata prose.");
                Require(!commentVisible, "native PR leading comment red: standalone leading metadata comment must not render as prose");

                var activity = Subtab("Activity");
                Press(activity);
                WaitFor(() => vm.IsPrActivitySubTab && !firstBody.IsEffectivelyVisible, "Activity physically retires Summary surface");
                Press(Subtab("Summary"));
                var reopened = Description(first);
                WaitFor(() => Toggle(reopened) is not null && !Has(reopened, "generated bot metadata"),
                    "same exact row on fresh Summary visit restores scoped projection");
                Require(reopened.SourceText == exact && first.Model.Body == exact && Immutable(),
                    "reopened exact body and records unchanged");
                Select(second);
                var secondBody = Description(second);
                WaitFor(() => Has(secondBody, "fenced marker") && Has(secondBody, "literal marker") && Has(secondBody, "later ambiguous marker"),
                    "actual selected peer retains fenced, inline, and nonleading comments");
                Require(secondBody.SourceText == other && second.Model.Body == other, "peer raw bytes untouched");

                var loose = new MarkdownBody { PullRequestDescription = first.Model, OpenChatLinksExternally = true, EnableWebReferenceLinks = true };
                var streaming = new MarkdownBody { SourceText = exact, IsStreamingReply = true };
                // Internal init-only flag of the real native attachment body;
                // set it before source or mount, not through a test product API.
                var inert = new MarkdownBody();
                var inertFlag = typeof(MarkdownBody).GetProperty("InertAttachment", hidden)!;
                inertFlag.SetValue(inert, true);
                Require(inertFlag.GetValue(inert) is true, "exact synthetic native inert attachment mode before source admission");
                inert.SourceText = exact;
                var controls = new StackPanel { Children = { loose, streaming, inert } };
                var looseWindow = new Window { Width = 720, Height = 570, Content = new ScrollViewer { Content = controls } };
                ChatBrowserLink.SetLauncher(looseWindow, _ => Interlocked.Increment(ref launches));
                looseWindow.Show();
                try
                {
                    WaitFor(() => Has(loose, "generated bot metadata") && Has(streaming, "generated bot metadata") &&
                        Has(inert, "generated bot metadata"),
                        "unowned exact PR, generic streaming and inert preview retain literal comment");
                    Require(loose.SourceText == exact && streaming.SourceText == exact && inert.SourceText == exact &&
                        Immutable() && Volatile.Read(ref reads) == readCount,
                        "no source changes, commands, launch, refetch or independent state mutation");
                }
                finally { looseWindow.Close(); }
                Console.WriteLine("Native PR leading comment accepted: scoped metadata hidden, physical disclosure and original UTF16 ranges, peer/literal controls and immutable loaded data.");

                static ToggleButton? Toggle(MarkdownBody body) => body.GetVisualDescendants().OfType<ToggleButton>()
                    .SingleOrDefault(button => button.IsEffectivelyVisible && button.Classes.Contains("markdownDisclosureToggle"));
                static bool Has(MarkdownBody body, string token) => body.GetVisualDescendants().OfType<TextBlock>()
                    .Where(block => block.IsEffectivelyVisible && block.Bounds.Height > 0)
                    .Any(block => (block.Inlines is { Count: > 0 } inlines
                        ? string.Concat(inlines.OfType<Run>().Select(run => run.Text)) : block.Text ?? "").Contains(token, StringComparison.Ordinal));
                Button Subtab(string tab) => panel.GetVisualDescendants().OfType<Button>().Single(button =>
                    button.IsEffectivelyVisible && ReferenceEquals(button.Command, vm.SelectPullRequestSubTabCommand) &&
                    button.CommandParameter is string value && value == tab);
                bool Immutable() => vm.ActiveThread?.ThreadId == owner.ThreadId && Volatile.Read(ref launches) == 0 &&
                    observer.ReadComposerDraft(owner.ThreadId) == "Keep this local draft." &&
                    observer.GetThread(owner.ThreadId)!.Turns.Count == 0 && observer.ReadComposerQueue().Count == 0 &&
                    observer.FindLocalPullRequestThreadIds(firstUrl, project).Count == 0 &&
                    observer.FindLocalPullRequestThreadIds(secondUrl, project).Count == 0 &&
                    !Directory.EnumerateFileSystemEntries(checkout).Any();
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
