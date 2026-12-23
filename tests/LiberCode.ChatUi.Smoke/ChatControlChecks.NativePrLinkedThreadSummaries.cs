using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Controls;
using LiberCode.Core.Integrations;
using LiberCode.Core.Persistence;
using LiberCode.Core.Projects;
using LiberCode.ViewModels;
using LiberCode.Views;
using Microsoft.Data.Sqlite;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Frozen linkedThreads.test.ts:19, GitHub same-project local slice only.
    // All association and state evidence is real synthetic SQLite; the exact
    // local PR list observation is inert and cannot execute hosted operations.
    internal static void NativePrLinkedThreadSummaries()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string project = "native-pr-linked-threads";
        const string url = "https://github.com/acme/web/pull/7";
        const string otherNumber = "https://github.com/acme/web/pull/8";
        const string otherRepo = "https://github.com/acme/api/pull/7";
        const string raw = """
            [{"number":7,"title":"Exact synthetic PR seven","state":"OPEN","url":"https://github.com/acme/web/pull/7"},
             {"number":8,"title":"Exact synthetic PR eight","state":"OPEN","url":"https://github.com/acme/web/pull/8"}]
            """;
        var fixture = Directory.CreateTempSubdirectory("libercode-pr-linked-summaries-");
        var ghRepo = Environment.GetEnvironmentVariable("GH_REPO");
        var ghHost = Environment.GetEnvironmentVariable("GH_HOST");
        try
        {
            Environment.SetEnvironmentVariable("GH_REPO", null);
            Environment.SetEnvironmentVariable("GH_HOST", null);
            var database = Path.Combine(fixture.FullName, "fixture.db");
            using var store = new SqliteOrchestrationEngine(database);
            using var observer = SqliteOrchestrationEngine.OpenCurrentSchema(database);
            var checkout = fixture.CreateSubdirectory("web").FullName;
            store.WriteSetting("project.location:" + project, checkout);
            store.WriteSetting("project.location:foreign-local", fixture.CreateSubdirectory("foreign").FullName);
            store.WriteSetting("providers.enableUpdateChecks", "false");
            store.WriteSetting("providers.configured", "[]");
            ThreadRecord Add(string title, string owner = project) => store.CreateThread(owner, "Fixture", title, Selection);
            var active = Add("Linked active alpha");
            var settled = Add("Linked manual settled beta");
            var auto = Add("Linked automatic settled gamma");
            var archived = Add("Linked archived delta");
            var differentNumber = Add("Different number epsilon");
            var differentRepo = Add("Different repository zeta");
            var differentProject = Add("Foreign project eta", "foreign-local");
            var dismissed = Add("Dismissed theta");
            var deleted = Add("Deleted iota");
            var unlinked = Add("Unlinked kappa");
            var side = store.CreateLocalSideChat(active.ThreadId, project, "Private side lambda", Selection,
                active.RuntimeMode, active.InteractionMode);
            Require(side is not null, "actual side chat fixture exists");
            var expected = new[] { active, settled, auto, archived };
            foreach (var thread in expected.Append(dismissed).Append(deleted))
                Require(store.SetLocalPullRequestLink(project, thread.ThreadId, url, true),
                    "exact canonical local association persisted before changing its independent status");
            Require(store.SetLocalPullRequestLink(project, differentNumber.ThreadId, otherNumber, true) &&
                store.SetLocalPullRequestLink(project, differentRepo.ThreadId, otherRepo, true) &&
                store.SetLocalPullRequestLink("foreign-local", differentProject.ThreadId, url, true) &&
                store.SetLocalPullRequestLink(project, dismissed.ThreadId, url, false) &&
                !store.SetLocalPullRequestLink(project, side!.ThreadId, url, true),
                "different PR identities, local dismissal and side-link refusal are real durable fixture evidence");
            var state = new ThreadUiState(false, false, false, null, false, null, null, null);
            var at = new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);
            store.WriteThreadUiStates([
                new(settled.ThreadId, state with { IsSettled = true, SettledAt = at }),
                new(auto.ThreadId, state with { IsSettled = true, AutoSettleEnabled = true, SettledAt = at.AddDays(1) }),
                new(archived.ThreadId, state with { IsArchived = true, IsSettled = true, SettledAt = at.AddDays(2) })
            ]);
            store.DeleteThread(deleted.ThreadId);
            store.WriteComposerDraft(active.ThreadId, "Keep active local draft.");
            store.WriteComposerDraft(differentNumber.ThreadId, "Keep peer local draft.");
            // Synthetic legacy side link: existing writer rejects it, but a
            // previously persisted row must not bleed into the passive list.
            using (var sql = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = database, Pooling = false }.ToString()))
            {
                sql.Open();
                using var seed = sql.CreateCommand();
                seed.CommandText = """
                    INSERT INTO local_issue_thread_links(tracker,host_key,scope_key,issue_key,thread_id)
                    VALUES($tracker,'github.com','acme/web','7',$side);
                    """;
                seed.Parameters.AddWithValue("$tracker", "github\u001fpull-request");
                seed.Parameters.AddWithValue("$side", side.ThreadId);
                Require(seed.ExecuteNonQuery() == 1, "exact legacy side-chat link physically present");
            }
            Require(observer.FindLocalPullRequestThreadIds(url, project).SetEquals(
                    [active.ThreadId, settled.ThreadId, auto.ThreadId, differentProject.ThreadId]) &&
                observer.IsLocalPullRequestDismissed(project, dismissed.ThreadId, url) &&
                observer.GetThread(deleted.ThreadId) is null,
                "existing palette association scope remains unchanged and deleted, archived, dismissed, side excluded there");
            Require(Environment.GetEnvironmentVariable("LIBERCODE_DISABLE_APP_UPDATES") == "1" &&
                Environment.GetEnvironmentVariable("LIBERCODE_DISABLE_BACKGROUND_APP_UPDATES") == "1",
                "offline fixture disables both app update paths before constructing workspace");

            var vm = new MainWindowViewModel(store) { ActiveThread = store.GetThread(active.ThreadId) };
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
            var lists = 0;
            var machine = new ProjectMachine("fixture", (directory, exe, args, _, _, _) =>
            {
                Require(directory == checkout, "only synthetic authorized local checkout may be observed");
                if (exe == "git" && args.SequenceEqual(["remote", "-v"]))
                    return Task.FromResult((0, "origin https://github.com/acme/web.git (fetch)", ""));
                if (exe == "git") return Task.FromResult((1, "", ""));
                Require(exe == "gh" && args.Take(2).SequenceEqual(["pr", "list"]) &&
                    args.TakeLast(2).SequenceEqual(["--repo", "github.com/acme/web"]),
                    "only synthetic read of exact repository PR list is permitted");
                Interlocked.Increment(ref lists);
                return Task.FromResult((0, raw, ""));
            });
            typeof(MainWindowViewModel).GetField("_inspectorGitHub", hidden)!.SetValue(vm, new GitHubSourceControlService(machine));
            var panel = new RightPanelTabs { DataContext = vm };
            var window = new Window { Width = 950, Height = 900, Content = panel };
            var launches = new List<Uri>();
            ChatBrowserLink.SetLauncher(window, launches.Add);
            try
            {
                window.Show(); window.Activate();
                vm.SelectInspectorTabCommand.Execute("PR");
                WaitFor(() => Volatile.Read(ref lists) > 0 && vm.IsRightPanelOpen && vm.IsPullRequestTab &&
                    vm.InspectorRecentPullRequests.Count == 2 &&
                    vm.InspectorRecentPullRequests.Any(row => row.Number == 7 && row.Url == url) &&
                    vm.InspectorRecentPullRequests.Any(row => row.Number == 8 && row.Url == otherNumber),
                    "actual exact local repository observation has both canonical PR identities");
                var first = vm.InspectorRecentPullRequests.Single(row => row.Number == 7);
                var second = vm.InspectorRecentPullRequests.Single(row => row.Number == 8);
                Select(first);
                var toggle = panel.FindControl<Button>("TogglePrThreadLink")!;
                WaitFor(() => ReferenceEquals(vm.SelectedPullRequest, first) && vm.IsPullRequestDetailVisible &&
                    toggle.IsEffectivelyVisible && toggle.IsEffectivelyEnabled &&
                    first.ThreadLinkAction == T("取消当前会话关联"),
                    "actual selected canonical PR7 detail and existing own-link toggle are mounted");
                var originalLookups = Volatile.Read(ref lists);
                Require(Immutable(), "existing association, drafts, turns and queue remain unchanged");
                Console.WriteLine("native PR linked summaries preflight: actual exact PR7 detail, own existing toggle, durable active/settled/archived and negative local links, no browser or draft mutation");
                for (var i = 0; i < 20 && !expected.All(thread => VisibleTitle(thread.Title)); i++) Pump(30);
                if (!VisibleTitle(settled.Title) && !VisibleTitle(auto.Title) && !VisibleTitle(archived.Title))
                    Console.WriteLine("native PR linked summaries old outcome: own unlink toggle exists but no related local settled or archived conversation titles are mounted");
                Require(expected.All(thread => VisibleTitle(thread.Title)),
                    "native PR linked summaries red: actual selected PR7 must display its four exact local active, settled and archived conversation titles");
                var excluded = new[] { differentNumber, differentRepo, differentProject, dismissed, deleted, unlinked, side };
                Require(excluded.All(thread => !VisibleTitle(thread.Title)),
                    "no wrong PR, project, dismissed, deleted, unlinked or side title is displayed");
                Require(RowHasStatus(active.Title, T("未结案")) &&
                    RowHasStatus(settled.Title, T("已结案")) && RowHasStatus(auto.Title, T("已结案")) &&
                    RowHasStatus(archived.Title, T("已归档")) && RowHasStatus(archived.Title, T("已结案")),
                    "actual passive rows announce exact independent local settled and archived states");

                Select(second);
                WaitFor(() => ReferenceEquals(vm.SelectedPullRequest, second) &&
                    VisibleTitle(differentNumber.Title) && expected.All(thread => !VisibleTitle(thread.Title)),
                    "physical selection of the other exact PR retires all previous related summaries");
                Select(first);
                WaitFor(() => ReferenceEquals(vm.SelectedPullRequest, first) &&
                    expected.All(thread => VisibleTitle(thread.Title)) && !VisibleTitle(differentNumber.Title),
                    "returning to the original exact PR re-observes only its original local related summaries");
                Require(Immutable() && Volatile.Read(ref lists) == originalLookups,
                    "passive related conversation display and switching never writes associations or calls provider/browser");
                Console.WriteLine("native PR linked summaries accepted: four exact local titles and states, negatives excluded, physical PR switch and return, existing toggle and drafts unchanged");

                bool Immutable() => vm.ActiveThread?.ThreadId == active.ThreadId && launches.Count == 0 &&
                    observer.FindLocalPullRequestThreadIds(url, project).SetEquals(
                        [active.ThreadId, settled.ThreadId, auto.ThreadId, differentProject.ThreadId]) &&
                    observer.FindLocalPullRequestThreadIds(otherNumber, project).SetEquals([differentNumber.ThreadId]) &&
                    observer.FindLocalPullRequestThreadIds(otherRepo, project).SetEquals([differentRepo.ThreadId]) &&
                    observer.IsLocalPullRequestDismissed(project, dismissed.ThreadId, url) &&
                    observer.ReadComposerDraft(active.ThreadId) == "Keep active local draft." &&
                    observer.ReadComposerDraft(differentNumber.ThreadId) == "Keep peer local draft." &&
                    observer.GetThread(active.ThreadId)!.Turns.Count == 0 &&
                    observer.GetThread(differentNumber.ThreadId)!.Turns.Count == 0 && observer.ReadComposerQueue().Count == 0;

                bool VisibleTitle(string title) => panel.GetVisualDescendants().OfType<TextBlock>().Any(text =>
                    text.IsEffectivelyVisible && text.Bounds.Height > 0 && text.Text == title);
                bool RowHasStatus(string title, string status) => panel.GetVisualDescendants().OfType<TextBlock>()
                    .Where(text => text.IsEffectivelyVisible && text.Text == title)
                    .Any(text => text.GetVisualAncestors().OfType<Control>().Any(row =>
                        row.GetVisualDescendants().OfType<TextBlock>().Any(label => label.IsEffectivelyVisible && label.Text == status) &&
                        !row.GetVisualDescendants().OfType<TextBlock>().Any(label => label.IsEffectivelyVisible &&
                            expected.Append(differentNumber).Any(thread => thread.Title != title && thread.Title == label.Text))));
                static string T(string key) => (string)typeof(MainWindowViewModel).Assembly.GetType("LiberCode.ViewModels.UiText")!
                    .GetMethod("T", BindingFlags.Static | BindingFlags.Public)!.Invoke(null, [key])!;
                void Select(PullRequestItemViewModel value)
                {
                    if (ReferenceEquals(vm.SelectedPullRequest, value)) return;
                    if (vm.SelectedPullRequest is not null)
                    {
                        var back = panel.GetVisualDescendants().OfType<Button>().Single(button => button.IsEffectivelyVisible &&
                            ReferenceEquals(button.Command, vm.BackToPullRequestListCommand));
                        Press(back);
                        WaitFor(() => vm.SelectedPullRequest is null && vm.IsPullRequestListVisible, "physical Back restores the loaded list");
                    }
                    Button? row = null;
                    WaitFor(() => (row = panel.GetVisualDescendants().OfType<Button>().SingleOrDefault(button =>
                        button.IsEffectivelyVisible && ReferenceEquals(button.Command, vm.SelectPullRequestCommand) &&
                        ReferenceEquals(button.CommandParameter, value))) is not null,
                        "actual local list exposes exact PR row");
                    Press(row!);
                    WaitFor(() => ReferenceEquals(vm.SelectedPullRequest, value), "physical selection owns exactly the requested PR");
                }
                void Press(Control target)
                {
                    target.BringIntoView();
                    Point point = default;
                    WaitFor(() => target.IsEffectivelyVisible && target.IsEffectivelyEnabled && target.IsArrangeValid &&
                        target.Bounds.Width > 0 && target.Bounds.Height > 0 &&
                        window.InputHitTest(point = Center(target, window)) is Visual hit &&
                        (hit == target || target.IsVisualAncestorOf(hit)), "native exact PR control owns physical pointer target");
                    window.MouseMove(point); window.MouseDown(point, MouseButton.Left); window.MouseUp(point, MouseButton.Left); Pump(80);
                }
            }
            finally
            {
                window.Close();
                typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, []);
            }
        }
        finally
        {
            Environment.SetEnvironmentVariable("GH_REPO", ghRepo);
            Environment.SetEnvironmentVariable("GH_HOST", ghHost);
            fixture.Delete(recursive: true);
        }
    }
}
