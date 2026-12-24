using System.Reflection;
using System.Text.Json;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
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
    // Frozen pullRequestMarkdown.logic.test.ts:44 (69ad43e57e9d64f1).
    // Native subset only: ordinary top-level notes in a complete PR Summary.
    // Quoted/list definitions, media lifting, DOM anchors and video are not compared.
    internal static void NativePrSummaryFootnotes()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string project = "native-pr-summary-footnotes";
        const string start = "First note reference";
        const string distinct = "Second different note reference";
        const string repeat = "Repeated first note reference";
        const string noteA = "Exact destination alpha.";
        const string noteB = "Exact destination beta.";
        var padding = string.Join("\n\n", Enumerable.Range(1, 32).Select(i => $"Ordinary PR description paragraph {i}, harmless local fixture filler."));
        var exact = start + "[^a].\n\n" + padding + "\n\n" + distinct + "[^b].\n\n" + padding +
            "\n\n" + repeat + "[^a].\n\n" + padding + "\n\n[^a]: " + noteA + "\n\n[^b]: " + noteB;
        // An identical source on a different PR catches any source-only owner checks.
        var other = exact;
        const string firstUrl = "https://github.com/acme/web/pull/7";
        const string secondUrl = "https://github.com/acme/web/pull/8";
        var raw = JsonSerializer.Serialize(new[]
        {
            new { number = 7, title = "Exact offline PR seven", state = "OPEN", url = firstUrl, body = exact },
            new { number = 8, title = "Exact offline PR eight", state = "OPEN", url = secondUrl, body = other }
        });
        var root = Directory.CreateTempSubdirectory("libercode-pr-summary-footnotes-");
        try
        {
            var database = Path.Combine(root.FullName, "fixture.db");
            using var store = new SqliteOrchestrationEngine(database);
            using var observer = SqliteOrchestrationEngine.OpenCurrentSchema(database);
            var checkout = root.CreateSubdirectory("web").FullName;
            store.WriteSetting("project.location:" + project, checkout);
            store.WriteSetting("providers.enableUpdateChecks", "false");
            store.WriteSetting("providers.configured", "[]");
            var owner = store.CreateThread(project, "Fixture", "Own PR footnotes", Selection);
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
                var scroll = panel.FindControl<ScrollViewer>("InspectorPullRequestScroll")!;
                WaitFor(() => Blocks(firstBody).Any(b => Words(b).Contains(start, StringComparison.Ordinal)) &&
                    Blocks(firstBody).Any(b => Words(b).Contains(distinct, StringComparison.Ordinal)) &&
                    Blocks(firstBody).Any(b => Words(b).Contains(repeat, StringComparison.Ordinal)) &&
                    Blocks(firstBody).Any(b => Words(b).Contains(noteA, StringComparison.Ordinal)) &&
                    Blocks(firstBody).Any(b => Words(b).Contains(noteB, StringComparison.Ordinal)),
                    "actual selected PR Summary mounts all three prose references and both ordinary note destinations");
                var readCount = Volatile.Read(ref reads);
                Require(firstBody.SourceText == exact && first.Model.Body == exact && Immutable(),
                    "exact source, draft, loaded rows and launch count unchanged");
                Console.WriteLine("native PR Summary footnotes preflight: complete exact local selected body, three prose reference texts, two ordinary definition texts mounted; no external activation");
                for (var i = 0; i < 15 && References(firstBody).Length == 0; i++) Pump(30);
                var refs = References(firstBody);
                var backs = BackButtons(firstBody);
                if (refs.Length == 0 && backs.Length == 0)
                    Console.WriteLine("native PR Summary footnotes old outcome: ordinary note source mounts but supplies no local destination/return controls");
                Require(refs.Length == 3 && backs.Length == 2,
                    "native PR Summary footnotes red: three ordinary same-body references must mount two destination and return controls");
                Require(refs.Select(b => b.Content as string).SequenceEqual(new[] { "[1]", "[2]", "[1]" }),
                    "native repeat references use first-appearance numbering across the complete description");
                var firstRef = refs[0];
                var distinctRef = refs[1];
                var repeatedRef = refs[2];
                var backA = backs.Single(b => AutomationProperties.GetName(b) is "Return to footnote reference a" or "返回脚注引用 a");
                var backB = backs.Single(b => AutomationProperties.GetName(b) is "Return to footnote reference b" or "返回脚注引用 b");
                Require(AutomationProperties.GetName(firstRef) is "Go to footnote a" or "跳到脚注 a" &&
                    AutomationProperties.GetName(distinctRef) is "Go to footnote b" or "跳到脚注 b" &&
                    AutomationProperties.GetName(repeatedRef) is "Go to footnote a" or "跳到脚注 a",
                    "three references announce their exact note IDs");

                Navigate(repeatedRef, backA, firstRef, "repeated first-note reference");
                Navigate(distinctRef, backB, repeatedRef, "different second-note reference");
                Navigate(firstRef, backA, repeatedRef, "original first-note reference");
                Require(Immutable() && firstBody.SourceText == exact && Volatile.Read(ref reads) == readCount,
                    "actual local reading navigation never changes drafts, source or issues extra reads");

                var referenceBeforeSwitch = firstRef;
                Select(second);
                var secondBody = Description(second);
                WaitFor(() => References(secondBody).Length == 3 && BackButtons(secondBody).Length == 2,
                    "fresh other PR with the same source owns an independent native footnote presentation");
                var peerRef = References(secondBody)[0];
                Require(!ReferenceEquals(peerRef, referenceBeforeSwitch) &&
                    !referenceBeforeSwitch.IsAttachedToVisualTree(), "switch retires the old reference rather than transferring its action");
                peerRef.BringIntoView();
                WaitFor(() => Hit(peerRef) is not null && peerRef.Focus(), "fresh peer reference is focused and physically visible");
                // Let the normal focus/BringIntoView layout complete before observing the stale event.
                Pump(120);
                var peerOffset = scroll.Offset;
                Pump(90);
                Require(scroll.Offset == peerOffset && Hit(peerRef) is not null && peerRef.IsKeyboardFocusWithin,
                    "peer native reading position and focus have settled before the delayed event");
                referenceBeforeSwitch.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Pump(90);
                Require(ReferenceEquals(vm.SelectedPullRequest, second) && scroll.Offset == peerOffset && peerRef.IsKeyboardFocusWithin,
                    "a delayed retired first-PR event cannot jump or steal focus in the same-source peer");
                Navigate(peerRef, BackButtons(secondBody).Single(b => AutomationProperties.GetName(b) is
                    "Return to footnote reference a" or "返回脚注引用 a"), References(secondBody)[2], "fresh peer reference");

                Select(first);
                var returned = Description(first);
                WaitFor(() => References(returned).Length == 3 && BackButtons(returned).Length == 2,
                    "returning to first PR creates fresh ordinary footnote controls");
                Require(!ReferenceEquals(References(returned)[0], referenceBeforeSwitch),
                    "old PR visit cannot regain its retired reference control");
                Require(firstBody.SourceText == exact && returned.SourceText == exact && first.Model.Body == exact &&
                    second.Model.Body == other && Immutable() && Volatile.Read(ref reads) == readCount,
                    "reading both PRs leaves source, draft, loaded snapshot, launch count, and thread linkage unchanged");
                Console.WriteLine("native PR Summary footnotes accepted: physical [1],[2],[1] destination/return and same-source peer stale event isolation, no launch/refetch/draft mutation");

                void Navigate(Button reference, Button back, Button otherRef, string name)
                {
                    reference.BringIntoView();
                    WaitFor(() => Hit(reference) is not null && Hit(back) is null && Hit(otherRef) is null,
                        name + " is visible separately from its offscreen destination and other occurrence");
                    var offset = scroll.Offset.Y;
                    PressVisible(reference, name);
                    WaitFor(() => Hit(back) is not null && back.IsKeyboardFocusWithin && scroll.Offset.Y > offset + 100,
                        name + " reaches its own real note destination through physical click");
                    PressVisible(back, name + " local return");
                    WaitFor(() => Hit(reference) is not null && reference.IsKeyboardFocusWithin && Hit(otherRef) is null,
                        name + " returns to the exact clicked occurrence");
                }

                bool Immutable() => vm.ActiveThread?.ThreadId == owner.ThreadId && Volatile.Read(ref launches) == 0 &&
                    observer.ReadComposerDraft(owner.ThreadId) == "Keep this local draft." &&
                    observer.GetThread(owner.ThreadId)!.Turns.Count == 0 && observer.ReadComposerQueue().Count == 0 &&
                    observer.FindLocalPullRequestThreadIds(firstUrl, project).Count == 0 &&
                    observer.FindLocalPullRequestThreadIds(secondUrl, project).Count == 0 &&
                    !Directory.EnumerateFileSystemEntries(checkout).Any();
                static Button[] References(MarkdownBody body) => body.GetVisualDescendants().OfType<Button>()
                    .Where(b => b.IsEffectivelyVisible && b.Classes.Contains("file-markdown-footnote-ref")).ToArray();
                static Button[] BackButtons(MarkdownBody body) => body.GetVisualDescendants().OfType<Button>()
                    .Where(b => b.IsEffectivelyVisible && b.Classes.Contains("file-markdown-footnote-back")).ToArray();
                static IEnumerable<FindTextBlock> Blocks(MarkdownBody body) => body.GetVisualDescendants().OfType<FindTextBlock>()
                    .Where(block => block.IsEffectivelyVisible && block.Bounds.Height > 0);
                static string Words(FindTextBlock block) => block.Inlines is { Count: > 0 } inlines
                    ? string.Concat(inlines.OfType<Run>().Select(run => run.Text)) : block.Text ?? "";
                Point? Hit(Button button)
                {
                    if (button is not { IsEffectivelyVisible: true, IsEffectivelyEnabled: true,
                        Bounds: { Width: > 0, Height: > 0 } }) return null;
                    foreach (var y in new[] { .5, .85, .15 })
                        foreach (var x in new[] { .5, .85, .15 })
                            if (button.TranslatePoint(new Point(button.Bounds.Width * x, button.Bounds.Height * y), window) is { } point &&
                                window.InputHitTest(point) is Visual visual &&
                                (ReferenceEquals(visual, button) || button.IsVisualAncestorOf(visual))) return point;
                    return null;
                }
                void PressVisible(Button button, string reason)
                {
                    WaitFor(() => Hit(button) is not null, reason);
                    var point = Hit(button)!.Value;
                    window.MouseMove(point); window.MouseDown(point, MouseButton.Left); window.MouseUp(point, MouseButton.Left); Pump(120);
                }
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
