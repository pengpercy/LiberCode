using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using LiberCode.Core.Integrations;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativePrQueryRanking()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string query = "welcome wizard";
        // Both rows qualify for the local search. Only the older row mentions both terms in its title.
        // Empty logins keep the real row constructor off the avatar network path.
        var recent = new PullRequestDetail(2, "Unrelated work", "OPEN", "", "pingdotgg/t3code",
            "feat/welcome-wizard", "main", "", 1, 0, 1, "", new DateTimeOffset(2026, 8, 1, 0, 0, 0, TimeSpan.Zero),
            Checks: [new("CI", "FAILURE", "")]);
        var titled = recent with
        {
            Number = 1, Title = "Add the welcome wizard", HeadRefName = "feat/branch-1", Checks = null,
            UpdatedAt = new DateTimeOffset(2026, 7, 1, 0, 0, 0, TimeSpan.Zero)
        };
        var root = Directory.CreateTempSubdirectory("lc-pr-rank-");
        try
        {
            using var store = new SqliteOrchestrationEngine(Path.Combine(root.FullName, "fixture.db"));
            store.WriteSetting("providers.enableUpdateChecks", "false");
            store.WriteSetting("providers.configured", "[]");
            store.WriteSetting("project.location:ranking", root.FullName);
            var thread = store.CreateThread("ranking", "Fixture", "PR ranking", Selection);
            var vm = new MainWindowViewModel(store) { ActiveThread = thread };
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
            // Mount the panel before selecting the test-only tab so the regular
            // async GitHub refresh does not replace these inert preloaded rows.
            vm.IsRightPanelOpen = true;
            typeof(MainWindowViewModel).GetField("_activeRightPanelTab", hidden)!.SetValue(vm, "PR");
            var loaded = PullRequestListProjection.Rank([titled, recent]).Select(row => new PullRequestItemViewModel(row)).ToArray();
            foreach (var row in loaded) vm.InspectorRecentPullRequests.Add(row);
            var panel = new RightPanelTabs { DataContext = vm };
            var window = new Window { Width = 720, Height = 740, Content = panel };
            try
            {
                window.Show();
                Pump(260);
                var input = panel.FindControl<TextBox>("PrListQuery")!;
                var checks = panel.FindControl<CheckBox>("PassingPrChecksFilter")!;
                Require(vm.IsPullRequestListVisible && loaded.Select(item => item.Number).SequenceEqual([2, 1]) &&
                    Rows().SequenceEqual(loaded) && input.IsEffectivelyVisible && input.Focus(),
                    "the original list exposes both anonymous PRs, newest first");
                window.KeyTextInput(query);
                Pump(150);
                var found = Rows();
                Require(input.Text == query && vm.PullRequestQuery == query && found.Length == 2 &&
                    found.Contains(loaded[0]) && found.Contains(loaded[1]), "both original rows match the local query");
                Console.WriteLine($"PR ranking: 2,1 -> {string.Join(",", found.Select(item => item.Number))}");
                Require(found.SequenceEqual([loaded[1], loaded[0]]),
                    "the older PR with the title match must precede a newer branch-only match");
                Press(Buttons().First());
                Require(ReferenceEquals(vm.SelectedPullRequest, loaded[1]) && vm.IsPullRequestDetailVisible,
                    "the first ranked result opens the original matching detail");
                Press(panel.GetVisualDescendants().OfType<Button>().Single(b => b.IsEffectivelyVisible &&
                    ReferenceEquals(b.Command, vm.BackToPullRequestListCommand)));
                Require(input.Text == query && Rows().SequenceEqual([loaded[1], loaded[0]]),
                    "Back preserves the ranked results and query");
                Press(checks);
                Require(checks.IsChecked == true && Rows().SequenceEqual([loaded[1]]),
                    "checks still intersect the local query");
                Press(checks);
                Require(checks.IsChecked == false && Rows().SequenceEqual([loaded[1], loaded[0]]) && input.Focus(),
                    "removing checks restores the same sorted objects");
                input.SelectAll();
                window.KeyTextInput("   ");
                Pump(130);
                Require(string.IsNullOrWhiteSpace(input.Text) && Rows().SequenceEqual(loaded) &&
                    vm.InspectorRecentPullRequests.SequenceEqual(loaded) && vm.SelectedPullRequest is null &&
                    vm.ActiveThread?.ThreadId == thread.ThreadId && store.GetThread(thread.ThreadId)!.Turns.Count == 0,
                    "blank search restores the prior order without changing the conversation or source list");
                Console.WriteLine("PR ranking: detail, Back, checks and blank query preserve row identity.");

                Button[] Buttons() => panel.GetVisualDescendants().OfType<Button>().Where(b => b.IsEffectivelyVisible &&
                    ReferenceEquals(b.Command, vm.SelectPullRequestCommand) && b.CommandParameter is PullRequestItemViewModel).ToArray();
                PullRequestItemViewModel[] Rows() => Buttons().Select(b => (PullRequestItemViewModel)b.CommandParameter!).ToArray();
                void Press(Button button)
                {
                    WaitFor(() => button.IsEffectivelyVisible && button.IsEffectivelyEnabled &&
                        window.InputHitTest(Center(button, window)) is Visual hit &&
                        (hit == button || button.IsVisualAncestorOf(hit)), "the visible control owns its center");
                    Click(window, button);
                }
            }
            finally
            {
                window.Close();
                typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
            }
        }
        finally { root.Delete(recursive: true); }
    }
}
