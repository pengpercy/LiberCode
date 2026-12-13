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
    internal static void NativePrChecksFilter()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        // Anonymous offline records: no avatar request, provider or GitHub process.
        const string snapshot = """
            [
              {"number":1,"state":"OPEN","title":"Green build","statusCheckRollup":[{"status":"COMPLETED","conclusion":"SUCCESS"}]},
              {"number":2,"state":"OPEN","title":"Broken build","statusCheckRollup":[{"status":"COMPLETED","conclusion":"FAILURE"}]},
              {"number":3,"state":"OPEN","title":"Build running","statusCheckRollup":[{"status":"IN_PROGRESS"}]},
              {"number":4,"state":"OPEN","title":"No checks yet"}
            ]
            """;
        var root = Directory.CreateTempSubdirectory("libercode-pr-filter-");
        try
        {
            using var store = new SqliteOrchestrationEngine(Path.Combine(root.FullName, "fixture.db"));
            store.WriteSetting("project.location:pr-filter", root.FullName);
            var thread = store.CreateThread("pr-filter", "Fixture", "PR filter", Selection);
            var vm = new MainWindowViewModel(store) { ActiveThread = thread };
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
            typeof(MainWindowViewModel).GetField("_activeRightPanelTab", hidden)!.SetValue(vm, "PR");
            vm.IsRightPanelOpen = true;
            var parse = typeof(GitHubSourceControlService).GetMethod("ParsePullRequestDetailsJson",
                BindingFlags.Static | BindingFlags.NonPublic)!;
            var parsed = (IReadOnlyList<PullRequestDetail>)parse.Invoke(null, [snapshot, "fixture/repo"])!;
            var loaded = PullRequestListProjection.Rank(parsed).Select(item => new PullRequestItemViewModel(item)).ToArray();
            foreach (var row in loaded) vm.InspectorRecentPullRequests.Add(row);
            var panel = new RightPanelTabs { DataContext = vm };
            var window = new Window { Width = 690, Height = 590, Content = panel };
            try
            {
                window.Show();
                Pump(260);
                Button[] Buttons() => panel.GetVisualDescendants().OfType<Button>().Where(b => b.IsEffectivelyVisible &&
                    ReferenceEquals(b.Command, vm.SelectPullRequestCommand) && b.CommandParameter is PullRequestItemViewModel).ToArray();
                PullRequestItemViewModel[] Rows() => Buttons().Select(b => (PullRequestItemViewModel)b.CommandParameter!).ToArray();
                Require(vm.IsPullRequestListVisible && Rows().Select(r => r.Number).SequenceEqual([1, 2, 3, 4]),
                    "the native PR list displays the ranked passing, failed, pending and unknown fixture rows");
                var filter = panel.FindControl<CheckBox>("PassingPrChecksFilter");
                Require(filter is { IsEffectivelyVisible: true, IsEffectivelyEnabled: true },
                    "the native pull request list offers the checks filter");
                Click(window, filter!);
                Require(filter!.IsChecked == true && Rows().SequenceEqual([loaded[0], loaded[3]]) &&
                        vm.InspectorRecentPullRequests.SequenceEqual(loaded) && vm.SelectedPullRequest is null,
                    "passing retains unknown checks without replacing, reordering or selecting the underlying rows");
                Click(window, Buttons().Last());
                Require(ReferenceEquals(vm.SelectedPullRequest, loaded[3]) && vm.IsPullRequestDetailVisible,
                    "the unknown-check row still opens its own exact detail");
                Click(window, panel.GetVisualDescendants().OfType<Button>().Single(b => b.IsEffectivelyVisible &&
                    ReferenceEquals(b.Command, vm.BackToPullRequestListCommand)));
                Require(Rows().SequenceEqual([loaded[0], loaded[3]]), "Back preserves the checks filter");
                var updated = new PullRequestItemViewModel(loaded[1].Model with { Checks = [new("CI", "SUCCESS", "")] });
                vm.InspectorRecentPullRequests[1] = updated;
                Pump(130);
                Require(Rows().SequenceEqual([loaded[0], updated, loaded[3]]),
                    "a newly passing row appears from a replaced snapshot without toggling the filter");
                Click(window, filter!);
                Require(filter!.IsChecked == false && Rows().SequenceEqual(vm.InspectorRecentPullRequests) &&
                    vm.ActiveThread?.ThreadId == thread.ThreadId && store.GetThread(thread.ThreadId)!.Turns.Count == 0,
                    "clearing restores the current ranked list without sending anything or switching threads");
                Click(window, filter!);
                Require(filter!.IsChecked == true, "the filter is active before the checkout changes");
                typeof(MainWindowViewModel).GetMethod("RefreshRichPullRequestScope", hidden)!
                    .Invoke(vm, [Path.Combine(root.FullName, "other-checkout")]);
                Pump(100);
                Require(filter.IsChecked == false && Rows().Length == 0 && vm.SelectedPullRequest is null,
                    "changing checkout clears both the previous list and its transient filter");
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
