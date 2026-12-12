using System.Reflection;
using Avalonia.Controls;
using Avalonia.VisualTree;
using LiberCode.Core.Integrations;
using LiberCode.Core.Persistence;
using LiberCode.Core.Projects;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativePullRequestReviewVerdicts()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        var root = Directory.CreateTempSubdirectory("libercode-pr-review-verdicts-");
        try
        {
            using var store = new SqliteOrchestrationEngine(Path.Combine(root.FullName, "fixture.db"));
            var checkout = root.CreateSubdirectory("checkout").FullName;
            store.WriteSetting("project.location:review-verdict-fixture", checkout);
            var thread = store.CreateThread("review-verdict-fixture", "Review fixture", "PR verdicts", Selection);
            var vm = new MainWindowViewModel(store) { ActiveThread = thread };
            var launches = new List<string[]>();
            var fake = new GitHubSourceControlService(new ProjectMachine("fixture", (directory, exe, args, _, _, _) =>
            {
                Require(directory == checkout, "reads stay in the explicitly bound fake checkout");
                if (exe == "git" && args[0] == "remote")
                    return Task.FromResult((0, "origin https://github.com/owner/verdicts.git (fetch)", ""));
                if (exe == "git") return Task.FromResult((1, "", ""));
                Require(exe == "gh" && args.Take(2).SequenceEqual(["pr", "list"]) &&
                    args.Zip(args.Skip(1)).Any(pair => pair is ("--repo", "github.com/owner/verdicts")),
                    "only inert read-only PR list against the bound repository is allowed");
                lock (launches) launches.Add(args.ToArray());
                // Empty top-level author keeps the unrelated avatar downloader out of this scenario.
                return Task.FromResult((0, """
                    [
                      {"number":11,"title":"First verdict fixture","state":"OPEN","url":"https://github.com/owner/verdicts/pull/11",
                        "reviewRequests":[{"login":"requested-only"}],
                        "reviews":[
                          {"author":{"login":"bilal"},"state":"APPROVED","submittedAt":"2026-07-03T00:00:00Z"},
                          {"author":{"login":"bilal"},"state":"CHANGES_REQUESTED","submittedAt":"2026-07-01T00:00:00Z"},
                          {"author":{"login":"octocat"},"state":"CHANGES_REQUESTED","submittedAt":"2026-07-02T00:00:00Z"},
                          {"author":{"login":"octocat"},"state":"COMMENTED","submittedAt":"2026-07-04T00:00:00Z"}
                        ]},
                      {"number":22,"title":"Second verdict fixture","state":"OPEN","url":"https://github.com/owner/verdicts/pull/22",
                        "reviewRequests":[{"login":"second-request"}],
                        "reviews":[
                          {"author":{"login":"bilal"},"state":"CHANGES_REQUESTED","submittedAt":"2026-07-05T00:00:00Z"},
                          {"author":{"login":"dismissed-review"},"state":"APPROVED","submittedAt":"2026-07-05T00:00:00Z"},
                          {"author":{"login":"dismissed-review"},"state":"DISMISSED","submittedAt":"2026-07-06T00:00:00Z"}
                        ]}
                    ]
                    """, ""));
            }));
            typeof(MainWindowViewModel).GetField("_inspectorGitHub", hidden)!.SetValue(vm, fake);
            var panel = new RightPanelTabs { DataContext = vm };
            var window = new Window { Width = 800, Height = 850, Content = panel };
            try
            {
                window.Show();
                Pump(120);
                Click(window, VisibleButton(b => Equals(b.CommandParameter, "PR")));
                Await(() => vm.SelectedPullRequest?.Number == 11, "the actual PR tab opens the confirmed repository");
                Open(11);
                Await(() => Verdicts().Length == 2, "the native PR Summary shows both effective review verdicts");
                var (bilal, octocat) = (Verdicts()[0], Verdicts()[1]);
                Require(bilal is "bilal · 已批准" or "bilal · Approved" &&
                    octocat is "octocat · 要求修改" or "octocat · Changes requested" &&
                    VisibleTexts().Contains("requested-only"), "newest decisive reviews win and invited reviewers remain separate");
                Open(22);
                Await(() => Verdicts().Length == 1 && Verdicts()[0] is "bilal · 要求修改" or "bilal · Changes requested",
                    "switching real PR rows shows only the second PR verdict, without a dismissed reviewer");
                Require(VisibleTexts().Contains("second-request") && !VisibleTexts().Contains("requested-only"),
                    "the second PR retains its own invited reviewers only");
                lock (launches) Require(launches.Count == 1 && launches[0].Any(value => value.Split(',').Contains("reviews")),
                    "all verdicts arrived in a single bound read with no per-item network command");

                Button VisibleButton(Func<Button, bool> predicate) => panel.GetVisualDescendants().OfType<Button>()
                    .Single(button => button.IsEffectivelyVisible && predicate(button));
                void Open(int number)
                {
                    Click(window, VisibleButton(button => ReferenceEquals(button.Command, vm.BackToPullRequestListCommand)));
                    Await(() => vm.SelectedPullRequest is null, "the real back button restores the known PR list");
                    Click(window, VisibleButton(button => ReferenceEquals(button.Command, vm.SelectPullRequestCommand) &&
                        button.CommandParameter is PullRequestItemViewModel item && item.Number == number));
                    Await(() => vm.SelectedPullRequest?.Number == number && vm.IsPrSummarySubTab, "the selected real PR row opens Summary");
                }
                string[] Verdicts() => panel.FindControl<ItemsControl>("PullRequestReviewVerdicts")?
                    .GetVisualDescendants().OfType<TextBlock>().Where(text => text.IsEffectivelyVisible)
                    .Select(text => text.Text ?? "").ToArray() ?? [];
                string[] VisibleTexts() => panel.GetVisualDescendants().OfType<TextBlock>().Where(text => text.IsEffectivelyVisible)
                    .Select(text => text.Text ?? "").ToArray();
            }
            finally
            {
                window.Close();
                typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
            }
        }
        finally { root.Delete(recursive: true); }

        static void Await(Func<bool> condition, string description)
        {
            for (var elapsed = 0; elapsed < 5000 && !condition(); elapsed += 20) Pump(20);
            Require(condition(), description);
        }
    }
}
