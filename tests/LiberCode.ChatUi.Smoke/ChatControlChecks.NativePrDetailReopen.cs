using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using LiberCode.Core.Integrations;
using LiberCode.Core.Persistence;
using LiberCode.Core.Projects;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativePrDetailReopen()
    {
        // Frozen ReopenClosedViewShortcut.browser.test.tsx:227, native local view only.
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string snapshot = """
            [
              {"number":43,"title":"Other pull request","state":"OPEN",
               "url":"https://github.com/pingdotgg/t3code/pull/43"},
              {"number":42,"title":"Exact scoped pull request","state":"OPEN",
               "url":"https://github.com/pingdotgg/t3code/pull/42","headRefName":"feature-42","baseRefName":"main"}
            ]
            """;
        const string missingSnapshot = """
            [{"number":43,"title":"Different surviving pull request","state":"OPEN",
              "url":"https://github.com/pingdotgg/t3code/pull/43"}]
            """;
        var fixture = Directory.CreateTempSubdirectory("libercode-pr-reopen-");
        try
        {
            using var store = new SqliteOrchestrationEngine(Path.Combine(fixture.FullName, "fixture.db"));
            var checkout = fixture.CreateSubdirectory("checkout").FullName;
            store.WriteSetting("providers.enableUpdateChecks", "false");
            store.WriteSetting("providers.configured", "[]");
            store.WriteSetting("project.location:one", checkout);
            var first = store.CreateThread("one", "One", "First", Selection);
            var peer = store.CreateThread("one", "One", "Peer", Selection);
            const string draft = "Unsent parent draft";
            store.WriteComposerDraft(first.ThreadId, draft);
            var vm = new MainWindowViewModel(store) { ActiveThread = first };
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
            var type = typeof(MainWindowViewModel);
            var requests = 0;
            var missing = false;
            var holdNext = 0;
            var readEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var releaseRead = new TaskCompletionSource<(int, string, string)>(TaskCreationOptions.RunContinuationsAsynchronously);
            var machine = new ProjectMachine("fixture", (directory, exe, args, _, _, _) =>
            {
                Require(directory == checkout, "only the one isolated checkout can be read");
                if (exe == "git" && args[0] == "remote")
                    return Task.FromResult((0, "origin https://github.com/pingdotgg/t3code.git (fetch)", ""));
                if (exe == "git") return Task.FromResult((1, "", ""));
                Require(exe == "gh" && args.Take(2).SequenceEqual(["pr", "list"]),
                    "only an inert PR list read is allowed");
                Interlocked.Increment(ref requests);
                if (Interlocked.Exchange(ref holdNext, 0) == 1)
                {
                    readEntered.TrySetResult();
                    return releaseRead.Task;
                }
                return Task.FromResult((0, Volatile.Read(ref missing) ? missingSnapshot : snapshot, ""));
            });
            type.GetField("_inspectorGitHub", hidden)!.SetValue(vm, new GitHubSourceControlService(machine));
            var window = new MainWindow { Width = 1380, Height = 850, DataContext = vm };
            try
            {
                window.Show();
                window.Activate();
                Pump(165);
                var panel = window.FindControl<RightPanelTabs>("Inspector")!;
                vm.SelectInspectorTabCommand.Execute("PR");
                WaitFor(() => vm.SelectedPullRequest is { Number: 43 } && vm.IsPullRequestTab &&
                    vm.IsRightPanelOpen && vm.InspectorRecentPullRequests.Count == 2, "the inert local PR view mounts");
                Back();
                var input = panel.FindControl<TextBox>("PrListQuery")!;
                var checks = panel.FindControl<CheckBox>("PassingPrChecksFilter")!;
                Require(input.Focus(), "local list owns the physical query focus");
                window.KeyTextInput("feature-42");
                Pump(70);
                Press(checks);
                Require(input.Text == "feature-42" && checks.IsChecked == true, "local filter is visible and active");
                var chosen = panel.GetVisualDescendants().OfType<Button>().Single(b => b.IsEffectivelyVisible &&
                    ReferenceEquals(b.Command, vm.SelectPullRequestCommand) &&
                    b.CommandParameter is PullRequestItemViewModel { Number: 42 });
                Press(chosen);
                Require(vm.SelectedPullRequest is { Number: 42 } && vm.IsPullRequestDetailVisible,
                    "actual filtered row opens exact local PR #42");
                var exactBeforeClose = vm.SelectedPullRequest;
                ClosePr();
                Console.WriteLine("native PR reopen preflight: physically closed exact local detail #42 with active query/checks");
                Shortcut();
                Pump(160);
                if (!vm.IsRightPanelOpen || !vm.IsPullRequestTab)
                    Console.WriteLine("native PR reopen old outcome: physical Ctrl+Shift+T left PR closed");
                Require(vm.IsRightPanelOpen && vm.IsPullRequestTab,
                    "native PR reopen red: physical Ctrl+Shift+T must reopen the actual closed PR detail");
                WaitFor(() => vm.SelectedPullRequest is { Number: 42, Repository: "pingdotgg/t3code" } &&
                    vm.IsPullRequestDetailVisible && !ReferenceEquals(vm.SelectedPullRequest, exactBeforeClose) && panel.GetVisualDescendants().OfType<Button>().Any(b =>
                        b.IsEffectivelyVisible && ReferenceEquals(b.Command, vm.BackToPullRequestListCommand)),
                    "exact #42 detail remounts after ordinary local list refresh");
                Back();
                Require(input.Text == "feature-42" && checks.IsChecked == true &&
                    panel.GetVisualDescendants().OfType<Button>().Where(b => b.IsEffectivelyVisible &&
                        ReferenceEquals(b.Command, vm.SelectPullRequestCommand)).Select(b =>
                        ((PullRequestItemViewModel)b.CommandParameter!).Number).SequenceEqual([42]),
                    "Back preserves the exact query, checks and filtered row");
                PressPr42();
                ClosePr();
                var beforeHeldRefresh = vm.InspectorRecentPullRequests.ToArray();
                Interlocked.Exchange(ref holdNext, 1);
                Shortcut();
                WaitFor(() => readEntered.Task.IsCompleted && vm.IsPullRequestListVisible &&
                    vm.IsPullRequestTab && vm.IsRightPanelOpen && input.IsEffectivelyVisible,
                    "held inert exact reopen leaves a usable list rather than stale detail");
                Require(input.Focus(), "the pending list owns actual keyboard focus");
                input.SelectAll();
                window.KeyTextInput("other");
                Pump(70);
                Press(checks);
                Require(input.Text == "other" && checks.IsChecked == false && vm.SelectedPullRequest is null &&
                    !releaseRead.Task.IsCompleted, "manual filters supersede the pending exact-detail intent");
                releaseRead.TrySetResult((0, snapshot, ""));
                WaitFor(() => vm.InspectorRecentPullRequests.Count == 2 &&
                    !ReferenceEquals(vm.InspectorRecentPullRequests[0], beforeHeldRefresh[0]),
                    "the held ordinary inert refresh publishes fresh rows");
                Pump(100);
                Require(vm.SelectedPullRequest is null && vm.IsPullRequestListVisible && input.Text == "other" &&
                    checks.IsChecked == false && vm.VisibleInspectorPullRequests.Select(row => row.Number).SequenceEqual([43]),
                    "late exact #42 response must not overwrite the manually edited query or checks");
                // Empty query and disabled checks are essential: ordinary PR
                // refresh would otherwise auto-select the surviving first row.
                Require(input.Focus(), "query accepts physical clearing");
                input.SelectAll();
                window.KeyPress(Key.Back, RawInputModifiers.None, PhysicalKey.Backspace, null);
                window.KeyRelease(Key.Back, RawInputModifiers.None, PhysicalKey.Backspace, null);
                Pump(70);
                Require(input.Text == "" && checks.IsChecked == false && vm.VisibleInspectorPullRequests.Count == 2,
                    "negative reopen owns no filter suppressing the ordinary first-detail fallback");
                PressPr42();
                ClosePr();
                Require(vm.CanReopenClosedInspectorTab, "the next explicit close records a new local receipt");
                Volatile.Write(ref missing, true);
                Shortcut();
                WaitFor(() => vm.IsRightPanelOpen && vm.IsPullRequestTab &&
                    vm.InspectorRecentPullRequests.Select(row => row.Number).SequenceEqual([43]),
                    "ordinary inert refresh replaces the source list with only unrelated #43");
                Pump(100);
                Require(vm.SelectedPullRequest is null && vm.IsPullRequestListVisible &&
                    !panel.GetVisualDescendants().OfType<Button>().Any(b => b.IsEffectivelyVisible &&
                        ReferenceEquals(b.Command, vm.BackToPullRequestListCommand)) &&
                    panel.GetVisualDescendants().OfType<Button>().Any(b => b.IsEffectivelyVisible &&
                        ReferenceEquals(b.Command, vm.SelectPullRequestCommand) &&
                        b.CommandParameter is PullRequestItemViewModel { Number: 43 }),
                    "missing exact target must show list, never replacement detail or its detail actions");
                // A normal manual open retains the established default policy.
                ClosePr();
                Volatile.Write(ref missing, false);
                vm.SelectInspectorTabCommand.Execute("PR");
                WaitFor(() => vm.SelectedPullRequest is { Number: 43 } && vm.IsPullRequestDetailVisible &&
                    vm.InspectorRecentPullRequests.Select(row => row.Number).Order().SequenceEqual([42, 43]) &&
                    panel.GetVisualDescendants().OfType<Button>().Any(b => b.IsEffectivelyVisible && ReferenceEquals(b.Command, vm.BackToPullRequestListCommand)),
                    "manual reopening mounts #43 with fresh rows and detail controls; use this exact receipt for the peer guard");
                ClosePr();
                Require(vm.CanReopenClosedInspectorTab, "the final explicit detail close creates a fresh receipt");
                vm.ActiveThread = peer;
                Pump(165);
                Shortcut();
                Pump(165);
                Require(!vm.IsPullRequestTab && !vm.IsRightPanelOpen &&
                    vm.ActiveThread?.ThreadId == peer.ThreadId && store.ReadComposerDraft(first.ThreadId) == draft &&
                    store.GetThread(first.ThreadId)!.Turns.Count == 0 && store.GetThread(peer.ThreadId)!.Turns.Count == 0 &&
                    store.ReadComposerQueue().Count == 0 && requests > 0,
                    "the closed local detail cannot cross conversation visits or alter drafts, queues or provider turns");

                void PressPr42() => Press(panel.GetVisualDescendants().OfType<Button>().Single(b =>
                    b.IsEffectivelyVisible && ReferenceEquals(b.Command, vm.SelectPullRequestCommand) &&
                    b.CommandParameter is PullRequestItemViewModel { Number: 42 }));
                void Shortcut()
                {
                    const RawInputModifiers modifiers = RawInputModifiers.Control | RawInputModifiers.Shift;
                    window.KeyPress(Key.T, modifiers, PhysicalKey.T, "T");
                    window.KeyRelease(Key.T, modifiers, PhysicalKey.T, "T");
                }
                void ClosePr()
                {
                    // Selection refresh can replace the entire inspector chip while the
                    // detail mounts. Never retain a button captured before hover/layout.
                    var off = new Point(window.ClientSize.Width / 2, window.ClientSize.Height / 2);
                    window.MouseMove(off);
                    Pump(40);
                    Button? aimedButton = null;
                    Point? aimedPoint = null, hoverPoint = null;
                    string last = "no current chip";
                    Button? CurrentCloseButton() => window.GetVisualDescendants().OfType<Button>().FirstOrDefault(b =>
                        ReferenceEquals(b.Command, vm.CloseInspectorTabCommand) &&
                        b.CommandParameter is InspectorTab { Id: "PR", IsSelected: true } tab &&
                        vm.InspectorTabs.Any(current => ReferenceEquals(current, tab)) &&
                        b.Classes.Contains("tabCloseBtn") && ReferenceEquals(TopLevel.GetTopLevel(b), window));
                    bool OwnsHit(Control control, Point point) => window.InputHitTest(point) is Visual hit &&
                        (ReferenceEquals(hit, control) || control.IsVisualAncestorOf(hit));
                    Point? SampleHit(Control control)
                    {
                        if (!control.IsEffectivelyVisible || !control.IsEffectivelyEnabled ||
                            control.Bounds.Width <= 0 || control.Bounds.Height <= 0) return null;
                        foreach (var y in new[] { .5, .25, .75 })
                        foreach (var x in new[] { .5, .25, .75 })
                            if (control.TranslatePoint(new Point(control.Bounds.Width * x, control.Bounds.Height * y), window) is { } point &&
                                point.X >= 0 && point.Y >= 0 && point.X < window.ClientSize.Width && point.Y < window.ClientSize.Height &&
                                OwnsHit(control, point)) return point;
                        return null;
                    }
                    try
                    {
                        WaitFor(() =>
                        {
                            var button = CurrentCloseButton();
                            var chip = button?.GetVisualAncestors().OfType<Border>()
                                .FirstOrDefault(b => b.Classes.Contains("inspectorTabChip"));
                            if (button is null || chip is null) { last = "no fresh mounted selected PR chip"; return false; }
                            last = $"chip={chip.Bounds}, hover={chip.IsPointerOver}, close={button.Bounds}, visible={button.IsEffectivelyVisible}";
                            if (SampleHit(button) is { } hit)
                            {
                                if (ReferenceEquals(aimedButton, button) && aimedPoint == hit && button.IsPointerOver) return true;
                                aimedButton = button;
                                aimedPoint = hit;
                                window.MouseMove(hit);
                                return false; // Let the actual pointer enter before resolving the current button again.
                            }
                            aimedButton = null;
                            aimedPoint = null;
                            if (SampleHit(chip) is { } hover)
                            {
                                if (hoverPoint == hover) { window.MouseMove(off); hoverPoint = null; }
                                else { window.MouseMove(hover); hoverPoint = hover; }
                            }
                            return false;
                        }, "the fresh selected PR chip exposes a real pointer-owned close button");
                    }
                    catch { Console.WriteLine($"native PR close pointer diagnostics: {last}"); throw; }
                    Require(aimedButton is not null && aimedPoint is { } point &&
                        ReferenceEquals(CurrentCloseButton(), aimedButton) && OwnsHit(aimedButton, point),
                        "the current exact PR close button still owns the physical point immediately before click");
                    // Exactly one physical press/release; do not invoke a command as fallback.
                    var click = aimedPoint!.Value;
                    window.MouseDown(click, MouseButton.Left);
                    window.MouseUp(click, MouseButton.Left);
                    Pump(110);
                    WaitFor(() => !vm.InspectorTabs.Any(tab => tab.Id == "PR") && !vm.IsRightPanelOpen,
                        "the real close button removes the PR tab");
                    var composer = window.GetVisualDescendants().OfType<TextBox>().FirstOrDefault(t => t.IsEffectivelyVisible &&
                        t.Text == vm.ComposerText && t.Focusable);
                    if (composer is not null) composer.Focus();
                }
                void Back()
                {
                    Press(panel.GetVisualDescendants().OfType<Button>().Single(b => b.IsEffectivelyVisible &&
                        ReferenceEquals(b.Command, vm.BackToPullRequestListCommand)));
                    Require(vm.IsPullRequestListVisible, "Back shows the local PR list");
                }
                void Press(Button button)
                {
                    WaitFor(() => button.IsEffectivelyVisible && button.IsEffectivelyEnabled &&
                        button.Bounds.Width > 0 && window.InputHitTest(Center(button, window)) is Visual hit &&
                        (ReferenceEquals(hit, button) || button.IsVisualAncestorOf(hit)), "the mounted PR control owns pointer hit");
                    Click(window, button);
                }
            }
            finally
            {
                releaseRead.TrySetResult((0, snapshot, ""));
                window.Close();
                type.GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
            }
        }
        finally { fixture.Delete(recursive: true); }
    }
}
