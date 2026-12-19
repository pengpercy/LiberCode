using System.Reflection;
using Avalonia.Controls;
using Avalonia.VisualTree;
using LiberCode.Core.Integrations;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeBranchPrDismissal()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string project = "branch-pr-dismissal";
        const string branch = "feature/current";
        const string url = "https://github.com/example/repo/pull/13";
        const string repository = "github.com/example/repo";
        const string raw = """
        [{"number":13,"title":"Fixture branch PR","state":"OPEN","url":"https://github.com/example/repo/pull/13",
          "headRefName":"feature/current","baseRefName":"main","author":{"login":"fixture"}}]
        """;
        using var folder = new TempInspectorFindDirectory();
        var database = Path.Combine(folder.Root.FullName, "fixture.db");
        string threadId, neighborId;
        using (var setup = new SqliteOrchestrationEngine(database))
        {
            setup.WriteSetting("project.location:" + project, folder.Root.FullName);
            setup.WriteSetting("providers.enableUpdateChecks", "false");
            setup.WriteSetting("providers.configured", "[]");
            threadId = setup.CreateThread(project, "Fixture", "Own conversation", Selection).ThreadId;
            neighborId = setup.CreateThread(project, "Fixture", "Other conversation", Selection).ThreadId;
            setup.WriteComposerDraft(threadId, "Keep the draft.");
        }
        var parse = typeof(GitHubSourceControlService).GetMethod("ParsePullRequestDetailsJson",
            BindingFlags.Static | BindingFlags.NonPublic)!;
        var snapshot = ((IReadOnlyList<PullRequestDetail>)parse.Invoke(null, [raw, "example/repo"])!).Single();
        Run(threadId, reopen: false, other: false);
        Run(neighborId, reopen: true, other: true);
        Run(threadId, reopen: true, other: false);
        Console.WriteLine("Native branch PR dismissal accepted: exact local unlink hides one hint, reopen preserves, relink restores.");

        void Run(string id, bool reopen, bool other)
        {
            using var store = SqliteOrchestrationEngine.OpenCurrentSchema(database);
            using var observer = SqliteOrchestrationEngine.OpenCurrentSchema(database);
            var vm = new MainWindowViewModel(store) { ActiveThread = store.GetThread(id) };
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
            typeof(MainWindowViewModel).GetField("_activeRightPanelTab", hidden)!.SetValue(vm, "PR");
            typeof(MainWindowViewModel).GetField("_isRightPanelOpen", hidden)!.SetValue(vm, true);
            var details = new ThreadDetails();
            var panel = new RightPanelTabs();
            var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("440,*") };
            grid.Children.Add(details);
            grid.Children.Add(panel);
            Grid.SetColumn(panel, 1);
            var window = new Window { Width = 1280, Height = 870, Content = grid };
            try
            {
                window.Show(); window.Activate(); Pump(80);
                details.DataContext = vm;
                panel.DataContext = vm;
                vm.IsDetailsGitAvailable = true;
                vm.DetailsBranchName = branch;
                var inspectorRow = new PullRequestItemViewModel(snapshot);
                var branchRow = new PullRequestItemViewModel(snapshot);
                typeof(MainWindowViewModel).GetMethod("BindInspectorReviewDraftSource", hidden)!
                    .Invoke(vm, [inspectorRow, repository, folder.Root.FullName]);
                vm.InspectorRecentPullRequests.Add(inspectorRow);
                vm.SelectedPullRequest = inspectorRow;
                var publish = typeof(MainWindowViewModel).GetMethod("PublishDetailsBranchPullRequest", hidden);
                if (publish is not null) publish.Invoke(vm, [branchRow, repository]);
                else vm.CurrentDetailsBranchPullRequest = branchRow;
                var card = details.FindControl<Button>("ThreadDetailsCurrentBranchPullRequest")!;
                Button? toggle = null;
                WaitFor(() => (toggle = panel.GetVisualDescendants().OfType<Button>().SingleOrDefault(control =>
                    control.Name == "TogglePrThreadLink" && control.IsEffectivelyVisible && control.IsEffectivelyEnabled)) is not null &&
                    vm.SelectedPullRequest == inspectorRow && vm.ActiveThread?.ThreadId == id &&
                    ReferenceEquals(vm.CurrentDetailsBranchPullRequest, branchRow),
                    "actual inspector has the same canonical OPEN PR and active owned conversation");
                if (other)
                {
                    Require(card.IsEffectivelyVisible && !Linked(id), "another conversation still shows its own ordinary branch hint");
                    return;
                }
                if (reopen)
                {
                    Require(!card.IsEffectivelyVisible && !Linked(id),
                        "fresh SQLite and native workspace restore only this thread dismissal");
                    Toggle(wantLinked: true);
                    WaitFor(() => card.IsEffectivelyVisible && ReferenceEquals(card.CommandParameter, branchRow),
                        "actual explicit relink restores the original raw open branch hint");
                }
                else
                {
                    Require(card.IsEffectivelyVisible && !Linked(id), "initial Open card is visible before any explicit association");
                    Toggle(wantLinked: true);
                    Toggle(wantLinked: false);
                    Require(ReferenceEquals(vm.CurrentDetailsBranchPullRequest, branchRow) &&
                        vm.SelectedPullRequest == inspectorRow && !Linked(neighborId),
                        "real unlink affects local association, not the raw branch snapshot or another conversation");
                    Console.WriteLine("Native branch PR dismissal preflight: actual Open hint and real durable link then unlink.");
                    Require(!card.IsEffectivelyVisible && card.DataContext is null,
                        "W1192 red: an explicitly unlinked own OPEN branch PR must disappear without closing its inspector detail");
                }
                Require(observer.ReadComposerDraft(threadId) == "Keep the draft." && observer.ReadComposerQueue().Count == 0 &&
                    observer.GetThread(threadId)!.Turns.Count == 0,
                    "the native local association actions never submit or rewrite conversation content");

                bool Linked(string owner) => observer.FindLocalPullRequestThreadIds(url, project).Contains(owner);

                void Toggle(bool wantLinked)
                {
                    toggle!.BringIntoView(); Pump(90);
                    Click(window, toggle);
                    WaitFor(() => Linked(id) == wantLinked && (wantLinked ? inspectorRow.ThreadLinkAction is "取消当前会话关联" or "Unlink Current Conversation" : inspectorRow.ThreadLinkAction is "关联当前会话" or "Link Current Conversation"),
                        "the real inspector button changed only the exact persisted local link");
                }
            }
            finally
            {
                window.Close();
                typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, []);
            }
        }
    }
}
