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
    internal static void NativeSidebarPullRequestsFocus()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string draft = "Keep the original composer draft";
        const string pendingFocus = "keyboard PR entry waits for the actual list input to become available";
        const string snapshot = """
            [{"number":42,"title":"Alpha links","state":"OPEN","url":"https://github.com/example/repo/pull/42"},
             {"number":43,"title":"Beta tests","state":"OPEN","url":"https://github.com/example/repo/pull/43"}]
            """;
        var root = Directory.CreateTempSubdirectory("lc-sidebar-pr-focus-");
        var path = Environment.GetEnvironmentVariable("PATH");
        var blocked = new TaskCompletionSource<(int, string, string)>(TaskCreationOptions.RunContinuationsAsynchronously);
        var cancelledFocusSnapshot = new TaskCompletionSource<(int, string, string)>(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            Environment.SetEnvironmentVariable("PATH", root.CreateSubdirectory("empty").FullName);
            var checkout = root.CreateSubdirectory("checkout").FullName;
            using var store = new SqliteOrchestrationEngine(Path.Combine(root.FullName, "desktop.db"));
            store.WriteSetting("providers.enableUpdateChecks", "false");
            store.WriteSetting("providers.configured", "[]");
            store.WriteSetting("project.location:local-pr-focus", checkout);
            var thread = store.CreateThread("local-pr-focus", "Fixture", "Owned draft", Selection);
            store.WriteComposerDraft(thread.ThreadId, draft);
            var vm = new MainWindowViewModel(store) { IsSidebarOpen = true, IsRightPanelOpen = false, IsThreadDetailsOpen = false };
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
            var reads = 0;
            var machine = new ProjectMachine("fixture", (directory, exe, args, _, _, _) =>
            {
                Require(directory == checkout, "only the exact temporary checkout may be read");
                if (exe == "git" && args[0] == "remote")
                    return Task.FromResult((0, "origin https://github.com/example/repo.git (fetch)", ""));
                if (exe == "git") return Task.FromResult((1, "", ""));
                Require(exe == "gh" && args.Take(2).SequenceEqual(["pr", "list"]),
                    "only the in-memory pull request list observation is allowed");
                return Interlocked.Increment(ref reads) switch
                {
                    1 => blocked.Task,
                    2 => cancelledFocusSnapshot.Task,
                    _ => Task.FromResult((0, snapshot, ""))
                };
            });
            var type = typeof(MainWindowViewModel);
            type.GetField("_inspectorGitHub", hidden)!.SetValue(vm, new GitHubSourceControlService(machine));
            var window = new MainWindow { DataContext = vm, Width = 1440, Height = 870 };
            try
            {
                window.Show();
                window.Activate();
                Pump(280);
                var sidebar = window.FindControl<WorkspaceSidebar>("Sidebar")!;
                var entry = sidebar.GetVisualDescendants().OfType<Button>().Single(item =>
                    ReferenceEquals(item.Command, vm.ShowToolCommand) && Equals(item.CommandParameter, "Pull requests"));
                var inspector = window.FindControl<RightPanelTabs>("Inspector")!;
                var query = inspector.FindControl<TextBox>("PrListQuery")!;
                var composer = window.FindControl<Composer>("ChatComposer")!.FindControl<TextBox>("MessageInput")!;
                var panes = window.FindControl<Grid>("PaneGrid")!;
                var seeded = vm.Threads.Single(candidate => candidate.ThreadId == thread.ThreadId);
                vm.SelectThreadCommand.Execute(seeded);
                Wait(() => vm.ActiveThread is { } active && active.ThreadId == thread.ThreadId && active.ProjectId == thread.ProjectId,
                    "the ordinary conversation selection owns the exact seeded project and thread");
                Wait(() => vm.CanWriteMainConversation && composer.IsEffectivelyVisible && composer.Text == draft,
                    "the mounted editable composer restores the seeded unsent draft");
                Require(window.IsActive && composer.Focus() && composer.IsFocused,
                    "the seeded composer can actually take native keyboard focus");
                Require(!vm.IsPullRequestTab && !vm.IsRightPanelOpen && Volatile.Read(ref reads) == 0,
                    $"the PR tab is inactive and panel closed before the keyboard request (tab={vm.ActiveRightPanelTab}, open={vm.IsRightPanelOpen})");
                Wait(() => !inspector.IsVisible && panes.ColumnDefinitions[2].Width.Value == 0,
                    "the native inspector is physically collapsed before requesting PR focus");
                // Frozen workspaceFocus.browser.test.ts:157 requests the
                // area before it mounts. Hide alone is insufficient evidence:
                // detach the exact existing native input, then reinsert it.
                var queryGrid = query.Parent as Grid ??
                    throw new InvalidOperationException("the exact PR query belongs to its native row Grid");
                var queryIndex = queryGrid.Children.IndexOf(query);
                Require(queryIndex >= 0 && ReferenceEquals(inspector.FindControl<TextBox>("PrListQuery"), query),
                    "the fixture locates the real named PR input and its original position");
                queryGrid.Children.RemoveAt(queryIndex);
                Require(!query.IsFocused && TopLevel.GetTopLevel(query) != window &&
                    !queryGrid.Children.Contains(query), "the exact PR input is actually unmounted, not merely hidden");
                var requestField = typeof(MainWindow).GetField("_cancelSidebarPullRequestsFocus", hidden)!;
                Require(requestField.GetValue(window) is null, "no older deferred PR focus request exists");
                EnterFromComposer(repeatWhileHeld: true);
                Wait(() => vm.IsRightPanelOpen && vm.IsPullRequestTab && Volatile.Read(ref reads) == 1,
                    "the real sidebar keyboard entry opens PR and starts its inert loader");
                Require(!query.IsFocused && TopLevel.GetTopLevel(query) != window &&
                    !queryGrid.Children.Contains(query) && !blocked.Task.IsCompleted && entry.IsFocused &&
                    ReferenceEquals(window.FocusManager?.GetFocusedElement(), entry) &&
                    requestField.GetValue(window) is Action && store.ReadComposerDraft(thread.ThreadId) == draft,
                    "waiting retains the exact real request while the native list target is unmounted");
                Console.WriteLine("Native PR focus frozen preflight: actual keyboard request retains its sidebar owner while exact named PR input is unmounted.");
                queryGrid.Children.Insert(queryIndex, query);
                Wait(() => ReferenceEquals(queryGrid.Children[queryIndex], query) &&
                    ReferenceEquals(inspector.FindControl<TextBox>("PrListQuery"), query) &&
                    TopLevel.GetTopLevel(query) == window && query.IsEffectivelyVisible &&
                    query.IsEffectivelyEnabled && query.Bounds.Width > 0 && query.Bounds.Height > 0,
                    "the exact reinserted PR input is mounted, laid out and ready before comparing focus");
                Wait(() => query.IsFocused && ReferenceEquals(window.FocusManager?.GetFocusedElement(), query) &&
                    requestField.GetValue(window) is null, pendingFocus);
                Require(!blocked.Task.IsCompleted && store.ReadComposerDraft(thread.ThreadId) == draft,
                    "the native request focuses the same mounted target and retires without waiting for PR data");
                Console.WriteLine("Native PR focus frozen vector: same query mounts and takes actual focus, exact request consumed before list data.");
                Require(blocked.TrySetResult((0, snapshot, "")), "publish the exact delayed list once");
                Wait(() => vm.InspectorRecentPullRequests.Count == 2, "both native fixtures arrive through the local loader");
                Require(vm.SelectedPullRequest is null && query.IsFocused,
                    "the first asynchronously loaded snapshot does not replace the keyboard-owned list with a detail");
                window.KeyTextInput("Beta");
                Wait(() => query.Text == "Beta" && vm.VisibleInspectorPullRequests.Select(row => row.Number).SequenceEqual([43]),
                    "an actual keystroke reaches the already focused native PR query and filters the loaded rows");

                vm.PullRequestQuery = "";
                vm.SelectInspectorTabCommand.Execute("Files");
                vm.IsRightPanelOpen = false;
                Pump(300);
                query.IsVisible = false;
                EnterFromComposer();
                Wait(() => vm.IsRightPanelOpen && vm.IsPullRequestTab && Volatile.Read(ref reads) == 2,
                    "a second explicit keyboard entry remains pending while the list is unready");
                Press(Key.Tab, PhysicalKey.Tab);
                var newer = window.FocusManager?.GetFocusedElement();
                Require(newer is not null && !ReferenceEquals(newer, entry) && !ReferenceEquals(newer, query),
                    "a newer real key navigation has visibly moved the focus");
                Require(!cancelledFocusSnapshot.Task.IsCompleted && !query.IsEffectivelyVisible,
                    "newer input cancels focus while the second list observation is still blocked");
                var previousList = vm.InspectorRecentPullRequests.ToArray();
                query.IsVisible = true;
                Wait(() => query.IsEffectivelyVisible && query.Bounds.Width > 0, "the cancelled target is now available");
                Require(cancelledFocusSnapshot.TrySetResult((0, snapshot, "")), "release the second list observation after cancellation");
                Wait(() => vm.InspectorRecentPullRequests.Count == 2 &&
                    vm.InspectorRecentPullRequests.All(row => !previousList.Contains(row)),
                    "the delayed refreshed rows actually arrive after the focus request was cancelled");
                Require(ReferenceEquals(window.FocusManager?.GetFocusedElement(), newer) && !query.IsFocused,
                    "newer keyboard navigation cancels the pending focus without snapping back even after the data arrives");

                var existing = vm.InspectorRecentPullRequests.Single(row => row.Number == 42);
                var rowButton = inspector.GetVisualDescendants().OfType<Button>().Single(button =>
                    button.IsEffectivelyVisible && ReferenceEquals(button.Command, vm.SelectPullRequestCommand) &&
                    ReferenceEquals(button.CommandParameter, existing));
                Click(window, rowButton);
                Wait(() => ReferenceEquals(vm.SelectedPullRequest, existing) && vm.IsPullRequestDetailVisible,
                    "an explicit selection still owns its detail");
                EnterFromComposer();
                Pump(180);
                Require(ReferenceEquals(vm.SelectedPullRequest, existing) && !query.IsFocused &&
                    vm.ComposerText == draft && composer.Text == draft && store.ReadComposerDraft(thread.ThreadId) == draft &&
                    store.GetThread(thread.ThreadId)!.Turns.Count == 0,
                    "an existing detail and the original unsent composer draft survive keyboard re-entry");

                vm.BackToPullRequestListCommand.Execute(null);
                vm.SelectInspectorTabCommand.Execute("Files");
                vm.IsRightPanelOpen = false;
                Pump(300);
                Require(window.InputHitTest(Center(entry, window)) is Visual mouseHit &&
                    (ReferenceEquals(mouseHit, entry) || entry.IsVisualAncestorOf(mouseHit)),
                    "the original pointer route owns the real sidebar button hit");
                Click(window, entry);
                Wait(() => Volatile.Read(ref reads) == 3 && vm.IsPullRequestDetailVisible,
                    "ordinary pointer entry retains the existing default first-detail navigation");
                Require(!query.IsFocused && vm.ComposerText == draft,
                    "ordinary pointer entry does not receive the keyboard-only list focus");
                Console.WriteLine("Native sidebar PR focus: waits for layout, survives real list data, preserves later navigation and draft.");

                void EnterFromComposer(bool repeatWhileHeld = false)
                {
                    Require(window.IsActive && composer.Focus() && composer.IsFocused,
                        "keyboard navigation starts in the real main composer");
                    for (var i = 0; i < 5 && !sidebar.IsKeyboardFocusWithin; i++) Press(Key.F6, PhysicalKey.F6);
                    Require(sidebar.IsKeyboardFocusWithin, "native workspace keyboard navigation enters the sidebar first");
                    for (var i = 0; i < 72 && !entry.IsFocused; i++) Press(Key.Tab, PhysicalKey.Tab);
                    Require(entry.IsFocused && ReferenceEquals(window.FocusManager?.GetFocusedElement(), entry),
                        "real F6/Tab navigation reaches the native sidebar pull request entry");
                    window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
                    if (repeatWhileHeld) window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
                    window.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
                    Pump(12);
                }

                void Press(Key key, PhysicalKey physical)
                {
                    window.KeyPress(key, RawInputModifiers.None, physical, null);
                    window.KeyRelease(key, RawInputModifiers.None, physical, null);
                    Pump(12);
                }

                static void Wait(Func<bool> condition, string reason)
                {
                    for (var i = 0; i < 78 && !condition(); i++) Pump(16);
                    Require(condition(), reason);
                }
            }
            finally
            {
                blocked.TrySetResult((1, "", ""));
                cancelledFocusSnapshot.TrySetResult((1, "", ""));
                window.Close();
                type.GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
            }
        }
        finally
        {
            Environment.SetEnvironmentVariable("PATH", path);
            root.Delete(recursive: true);
        }
    }
}
