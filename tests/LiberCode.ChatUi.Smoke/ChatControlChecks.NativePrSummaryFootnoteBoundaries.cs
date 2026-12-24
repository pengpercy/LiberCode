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
    // Final-only boundary evidence alongside the exact primary old/final fixture.
    // Read-only fixture PR Summary owns local controls; hidden, retired and loose
    // Markdown cannot borrow ownership, and unsupported container notes stay literal.
    internal static void NativePrSummaryFootnoteBoundaries()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string project = "native-pr-summary-footnote-boundaries";
        const string start = "First canonical note reference";
        const string repeat = "Repeated canonical note reference";
        const string noteA = "Exact destination alpha.";
        var padding = string.Join("\n\n", Enumerable.Range(1, 32).Select(i => $"Ordinary PR description paragraph {i}, harmless local fixture filler."));
        var exact = start + "[^a].\n\n" + padding + "\n\n" + repeat + "[^a].\n\n" + padding +
            "\n\n[^a]: " + noteA;
        const string other = "See[^a].\n\nAlso[^b] and[^a].\n\n> [^a]: Quoted note definition.\n\n- [^b]: Listed note definition.";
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
                WaitFor(() => References(firstBody).Length == 2 && BackButtons(firstBody).Length == 1 &&
                    Blocks(firstBody).Any(b => Words(b).Contains(noteA, StringComparison.Ordinal)),
                    "actual selected PR Summary mounts ordinary canonical note controls");
                var readCount = Volatile.Read(ref reads);
                Require(Immutable() && firstBody.SourceText == exact, "source and receipt unchanged before scope changes");

                var original = References(firstBody)[0];
                var originalBack = BackButtons(firstBody)[0];
                var activity = Subtab("Activity");
                Press(activity);
                WaitFor(() => vm.IsPrActivitySubTab && !vm.IsPrSummarySubTab && !original.IsEffectivelyVisible,
                    "physical Activity switch retires visible Summary scope");
                Require(activity.IsKeyboardFocusWithin || activity.Focus() && activity.IsKeyboardFocusWithin,
                    "visible Activity tab owns native focus");
                Pump(150);
                var activityOffset = scroll.Offset;
                original.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                originalBack.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Pump(120);
                Require(vm.IsPrActivitySubTab && ReferenceEquals(vm.SelectedPullRequest, first) &&
                    scroll.Offset == activityOffset && activity.IsKeyboardFocusWithin && Immutable(),
                    "delayed hidden Summary ref/return cannot navigate or steal focus while Activity owns the inspector");

                Press(Subtab("Summary"));
                var returned = Description(first);
                WaitFor(() => References(returned).Length == 2 && BackButtons(returned).Length == 1 &&
                    !ReferenceEquals(References(returned)[0], original) &&
                    !ReferenceEquals(BackButtons(returned)[0], originalBack),
                    "return to Summary rebuilds current controls instead of reviving retired visit");
                var beforeCollapse = References(returned)[0];
                var beforeCollapseBack = BackButtons(returned)[0];
                var collapse = panel.GetVisualDescendants().OfType<Button>().Single(button => button.IsEffectivelyVisible &&
                    ReferenceEquals(button.Command, vm.TogglePrDescriptionExpandedCommand));
                Press(collapse);
                void ReportCollapse(string phase) => Console.WriteLine(
                    $"native PR Summary collapse {phase}: expanded={vm.IsPrDescriptionExpanded}, " +
                    $"exactBody={ReferenceEquals(panel.FindControl<MarkdownBody>("PrSummaryFootnoteBody"), returned)}, " +
                    $"bodyAttached={returned.IsAttachedToVisualTree()}, bodyVisible={returned.IsEffectivelyVisible}, " +
                    $"oldAttached={beforeCollapse.IsAttachedToVisualTree()}, oldVisible={beforeCollapse.IsEffectivelyVisible}, " +
                    $"oldAncestor={ReferenceEquals(beforeCollapse.FindAncestorOfType<MarkdownBody>(), returned)}, oldHit={Hit(beforeCollapse) is not null}, " +
                    $"mountedVisibleReferences={References(returned).Count(button => button.IsAttachedToVisualTree())}, " +
                    $"mountedVisibleBacks={BackButtons(returned).Count(button => button.IsAttachedToVisualTree())}");
                ReportCollapse("after-click");
                try
                {
                    // Detached controls do not inherit the hidden ancestor's visibility.
                    // Corroborate actual collapsed state and exact mounted body, not a
                    // retired control's standalone effective-visibility flag.
                    WaitFor(() => !vm.IsPrDescriptionExpanded && ReferenceEquals(vm.SelectedPullRequest, first) &&
                        ReferenceEquals(panel.FindControl<MarkdownBody>("PrSummaryFootnoteBody"), returned) &&
                        returned.IsAttachedToVisualTree() && ReferenceEquals(returned.PullRequestDescription, first.Model) &&
                        returned.SourceText == exact && !returned.IsEffectivelyVisible &&
                        (!beforeCollapse.IsAttachedToVisualTree() || !beforeCollapse.IsEffectivelyVisible) &&
                        (!beforeCollapseBack.IsAttachedToVisualTree() || !beforeCollapseBack.IsEffectivelyVisible) &&
                        !References(returned).Any(button => button.IsAttachedToVisualTree()) &&
                        !BackButtons(returned).Any(button => button.IsAttachedToVisualTree()),
                        "physical description collapse hides the Summary note presentation");
                }
                catch (InvalidOperationException)
                {
                    ReportCollapse("failed");
                    throw;
                }
                ReportCollapse("confirmed");
                Require(collapse.Focus() && collapse.IsKeyboardFocusWithin, "collapsed description header owns focus");
                Pump(120);
                var collapsedOffset = scroll.Offset;
                beforeCollapse.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                beforeCollapseBack.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Pump(120);
                Require(!vm.IsPrDescriptionExpanded && scroll.Offset == collapsedOffset && collapse.IsKeyboardFocusWithin && Immutable(),
                    "delayed hidden collapsed ref/return cannot alter scroll, focus, source or draft");

                Press(collapse);
                var reopened = Description(first);
                WaitFor(() => References(reopened).Length == 2 && BackButtons(reopened).Length == 1 &&
                    !ReferenceEquals(References(reopened)[0], beforeCollapse) &&
                    !ReferenceEquals(BackButtons(reopened)[0], beforeCollapseBack),
                    "physical description reopen creates fresh exact local note controls");
                var freshRef = References(reopened)[1];
                var freshBack = BackButtons(reopened)[0];
                freshRef.BringIntoView();
                WaitFor(() => Hit(freshRef) is not null && Hit(freshBack) is null,
                    "fresh repeated origin is visible and destination is offscreen after reopen");
                var freshOffset = scroll.Offset.Y;
                PressVisible(freshRef, "physical repeated reference after reopen");
                WaitFor(() => Hit(freshBack) is not null && freshBack.IsKeyboardFocusWithin && scroll.Offset.Y > freshOffset + 100,
                    "fresh reopened scope can still navigate the actual owned destination");
                PressVisible(freshBack, "physical return after reopen");
                WaitFor(() => Hit(freshRef) is not null && freshRef.IsKeyboardFocusWithin,
                    "fresh reopened scope returns to exact clicked occurrence");

                Select(second);
                var unsupported = Description(second);
                WaitFor(() => Blocks(unsupported).Any(b => Words(b).Contains("See[^a]", StringComparison.Ordinal)) &&
                    Blocks(unsupported).Any(b => Words(b).Contains("Also[^b]", StringComparison.Ordinal)) &&
                    Blocks(unsupported).Any(b => Words(b).Contains("Quoted note definition.", StringComparison.Ordinal)) &&
                    Blocks(unsupported).Any(b => Words(b).Contains("Listed note definition.", StringComparison.Ordinal)),
                    "unsupported quoted/list definition source is rendered as ordinary literal text");
                Require(References(unsupported).Length == 0 && BackButtons(unsupported).Length == 0 &&
                    unsupported.SourceText == other && second.Model.Body == other,
                    "container definitions do not turn into native footnotes or alter source");
                Require(Immutable() && Volatile.Read(ref reads) == readCount,
                    "all real tab, collapse and PR changes use only loaded metadata and never activate a source");

                // Exact same trusted model on an arbitrary loose Markdown body must not
                // inherit the sole actual mounted PR Summary footnote authority.
                var loose = new MarkdownBody
                {
                    PullRequestDescription = first.Model,
                    OpenChatLinksExternally = true,
                    EnableWebReferenceLinks = true,
                };
                var looseWindow = new Window { Width = 720, Height = 570, Content = new ScrollViewer { Content = loose } };
                ChatBrowserLink.SetLauncher(looseWindow, _ => Interlocked.Increment(ref launches));
                looseWindow.Show();
                try
                {
                    WaitFor(() => Blocks(loose).Any(b => Words(b).Contains(start + "[^a]", StringComparison.Ordinal)) &&
                        Blocks(loose).Any(b => Words(b).Contains(noteA, StringComparison.Ordinal)),
                        "unopted loose Markdown mounts exact literal source and definition");
                    Require(loose.SourceText == exact && ReferenceEquals(loose.PullRequestDescription, first.Model) &&
                        References(loose).Length == 0 && BackButtons(loose).Length == 0 && Immutable() &&
                        Volatile.Read(ref reads) == readCount,
                        "unopted loose body cannot borrow mounted PR Summary note authority");
                }
                finally { looseWindow.Close(); }
                Console.WriteLine("native PR Summary footnote boundaries accepted: hidden Activity/collapse retire and restore fresh controls, unsupported containers and unopted body remain literal, no launch/refetch/write");

                Button Subtab(string tab) => panel.GetVisualDescendants().OfType<Button>().Single(button =>
                    button.IsEffectivelyVisible && ReferenceEquals(button.Command, vm.SelectPullRequestSubTabCommand) &&
                    button.CommandParameter is string value && value == tab);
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
