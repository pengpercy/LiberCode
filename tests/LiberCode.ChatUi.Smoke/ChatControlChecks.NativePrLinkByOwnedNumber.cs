using System.Reflection;
using Avalonia;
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
    internal static void NativePrLinkByOwnedNumber()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string project = "owned-pr-number";
        const string url = "https://github.com/acme/web/pull/42";
        const string foreign = "https://github.com/acme/api/pull/42";
        const string raw = """
            [{"number":42,"title":"Owned open PR 42","state":"OPEN","url":"https://github.com/acme/web/pull/42"}]
            """;
        var temp = Directory.CreateTempSubdirectory("libercode-pr-link-number-");
        var ghRepo = Environment.GetEnvironmentVariable("GH_REPO");
        var ghHost = Environment.GetEnvironmentVariable("GH_HOST");
        try
        {
            Environment.SetEnvironmentVariable("GH_REPO", null);
            Environment.SetEnvironmentVariable("GH_HOST", null);
            var database = Path.Combine(temp.FullName, "fixture.db");
            using var store = new SqliteOrchestrationEngine(database);
            using var observer = SqliteOrchestrationEngine.OpenCurrentSchema(database);
            store.WriteSetting("providers.enableUpdateChecks", "false");
            store.WriteSetting("providers.configured", "[]");
            store.WriteSetting("project.location:" + project, temp.CreateSubdirectory("acme-web").FullName);
            var directory = Path.Combine(temp.FullName, "acme-web");
            var owner = store.CreateThread(project, "Fixture", "Link only this conversation", Selection);
            var peer = store.CreateThread(project, "Fixture", "Other conversation", Selection);
            store.WriteComposerDraft(owner.ThreadId, "Owned unsent draft.");
            store.WriteComposerDraft(peer.ThreadId, "Unrelated unsent draft.");
            var vm = new MainWindowViewModel(store) { ActiveThread = owner };
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
            var lists = 0;
            var machine = new ProjectMachine("fixture", (checkout, exe, args, _, _, _) =>
            {
                Require(checkout == directory, "only the dedicated offline fixture checkout may be queried");
                if (exe == "git" && args.SequenceEqual(["remote", "-v"]))
                    return Task.FromResult((0, "origin https://github.com/acme/web.git (fetch)", ""));
                if (exe == "git") return Task.FromResult((1, "", ""));
                Require(exe == "gh" && args.Take(2).SequenceEqual(["pr", "list"]) &&
                    args.TakeLast(2).SequenceEqual(["--repo", "github.com/acme/web"]),
                    "only a read of the exact offline PR list is permitted");
                Interlocked.Increment(ref lists);
                return Task.FromResult((0, raw, ""));
            });
            typeof(MainWindowViewModel).GetField("_inspectorGitHub", hidden)!
                .SetValue(vm, new GitHubSourceControlService(machine));
            var panel = new RightPanelTabs { DataContext = vm };
            var window = new Window { Width = 850, Height = 830, Content = panel };
            var launches = new List<Uri>();
            ChatBrowserLink.SetLauncher(window, launches.Add);
            try
            {
                window.Show();
                window.Activate();
                vm.SelectInspectorTabCommand.Execute("PR");
                WaitFor(() => Volatile.Read(ref lists) > 0 && vm.IsRightPanelOpen && vm.IsPullRequestTab &&
                    vm.SelectedPullRequest is { Number: 42 } selected && selected.Url == url &&
                    selected.ThreadLinkAction.Length > 0 && vm.InspectorRecentPullRequests.Count == 1,
                    "the real snapshot opened the exact owned PR with its existing thread-link action");
                var row = vm.SelectedPullRequest!;
                var beforeLookups = Volatile.Read(ref lists);
                Button? back = null;
                WaitFor(() => (back = panel.GetVisualDescendants().OfType<Button>().SingleOrDefault(button =>
                    button.IsEffectivelyVisible && ReferenceEquals(button.Command, vm.BackToPullRequestListCommand))) is not null,
                    "actual PR detail offers its native Back button");
                Press(back!);
                WaitFor(() => vm.ActiveThread?.ThreadId == owner.ThreadId && vm.IsPullRequestListVisible &&
                    vm.SelectedPullRequest is null && panel.GetVisualDescendants().OfType<Button>()
                        .Any(button => button.IsEffectivelyVisible && ReferenceEquals(button.Command, vm.SelectPullRequestCommand) &&
                            ReferenceEquals(button.CommandParameter, row) && button.GetVisualDescendants().OfType<TextBlock>()
                                .Any(text => text.IsEffectivelyVisible && text.Text == row.Title)),
                    "the real PR list shows owned loaded #42 before any PR selection");
                Require(row.Url == url && observer.FindLocalPullRequestThreadIds(url, project).Count == 0 &&
                    launches.Count == 0, "independent SQLite and launch recorder show no pre-existing link or navigation");
                var field = panel.FindControl<TextBox>("PrListQuery")!;
                Require(field.IsEffectivelyVisible && field.IsEffectivelyEnabled,
                    "the real native PR list already exposes its single search field");
                Press(field);
                WaitFor(() => field.IsFocused, "physical pointer focuses the existing search editor");
                var primary = OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;
                TypeQuery("#42");
                Require(vm.SelectedPullRequest is null && vm.IsPullRequestListVisible &&
                    observer.FindLocalPullRequestThreadIds(url, project).Count == 0,
                    "typing in the existing search field does not select or associate the exact result");
                Console.WriteLine("W1110 native preflight: existing PR search accepted #42 without selection or an existing thread link.");
                var submit = panel.FindControl<Button>("LinkLoadedPrNumberButton");
                Require(submit is { IsEffectivelyVisible: true, IsEffectivelyEnabled: true },
                    "W1110 red: the existing PR search must offer explicit lookup of an owned bare number.");
                var action = submit!;
                TypeQuery("#41");
                if (action.IsEffectivelyVisible && action.IsEffectivelyEnabled) Press(action);
                Require(observer.FindLocalPullRequestThreadIds("https://github.com/acme/web/pull/41", project).Count == 0 &&
                    observer.FindLocalPullRequestThreadIds(url, project).Count == 0 && launches.Count == 0 &&
                    vm.SelectedPullRequest is null && vm.IsPullRequestListVisible,
                    "wrong number cannot select, create either link or navigate");
                TypeQuery("#42");
                WaitFor(() => action.IsEffectivelyVisible && action.IsEffectivelyEnabled,
                    "the genuine exact bare number enables lookup for the owned loaded PR");
                Require(observer.FindLocalPullRequestThreadIds(url, project).Count == 0 && vm.SelectedPullRequest is null,
                    "typing the bare number does not select or associate a PR before the explicit action");
                Press(action);
                Button? toggle = null;
                WaitFor(() => ReferenceEquals(vm.SelectedPullRequest, row) && vm.IsPullRequestDetailVisible &&
                    (toggle = panel.GetVisualDescendants().OfType<Button>().SingleOrDefault(button =>
                        button.Name == "TogglePrThreadLink" && button.IsEffectivelyVisible && button.IsEffectivelyEnabled))
                    is not null,
                    "lookup resolves the canonical owning-repository row and presents the existing explicit link action");
                Require(observer.FindLocalPullRequestThreadIds(url, project).Count == 0 && launches.Count == 0,
                    "looking up and selecting the row does not associate it or launch a browser");
                Press(toggle!);
                WaitFor(() => observer.FindLocalPullRequestThreadIds(url, project).SetEquals([owner.ThreadId]),
                    "an independent SQLite connection sees exactly the active thread and canonical own-repository link");
                Require(observer.FindLocalPullRequestThreadIds(foreign, project).Count == 0 &&
                    observer.FindLocalPullRequestThreadIds("https://github.com/acme/web/pull/41", project).Count == 0 &&
                    ReferenceEquals(vm.SelectedPullRequest, row) &&
                    vm.ActiveThread?.ThreadId == owner.ThreadId &&
                    observer.ReadComposerDraft(owner.ThreadId) == "Owned unsent draft." &&
                    observer.ReadComposerDraft(peer.ThreadId) == "Unrelated unsent draft." &&
                    observer.GetThread(owner.ThreadId)!.Turns.Count == 0 && observer.GetThread(peer.ThreadId)!.Turns.Count == 0 &&
                    observer.ReadComposerQueue().Count == 0 && launches.Count == 0 && Volatile.Read(ref lists) == beforeLookups,
                    "association preserves both drafts and turns, never selects a foreign PR; same-number foreign repo, provider and browser remain untouched");
                Console.WriteLine("W1110 native PR number link: physical #42 resolves the owned repository; only the explicit Link associates it.");

                void TypeQuery(string text)
                {
                    if (!field.IsFocused) Press(field);
                    window.KeyPress(Key.A, primary, PhysicalKey.A, "a");
                    window.KeyRelease(Key.A, primary, PhysicalKey.A, "a");
                    window.KeyTextInput(text);
                    WaitFor(() => field.Text == text && vm.PullRequestQuery == text,
                        "physical input reaches the existing bound PR search query");
                }

                void Press(Control target)
                {
                    target.BringIntoView();
                    Point point = default;
                    WaitFor(() => target.IsEffectivelyVisible && target.IsEffectivelyEnabled && target.IsArrangeValid &&
                        target.Bounds.Width > 0 && target.Bounds.Height > 0 &&
                        window.InputHitTest(point = Center(target, window)) is Visual hit &&
                        (hit == target || target.IsVisualAncestorOf(hit)),
                        "the native PR link control owns the physical pointer target");
                    window.MouseMove(point);
                    window.MouseDown(point, MouseButton.Left);
                    window.MouseUp(point, MouseButton.Left);
                }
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
