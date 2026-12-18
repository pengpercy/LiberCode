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
        var ghRepo = Environment.GetEnvironmentVariable("GH_REPO");
        var ghHost = Environment.GetEnvironmentVariable("GH_HOST");
        try
        {
            Environment.SetEnvironmentVariable("GH_REPO", null);
            Environment.SetEnvironmentVariable("GH_HOST", null);
            using var store = new SqliteOrchestrationEngine(Path.Combine(root.FullName, "fixture.db"));
            store.WriteSetting("providers.enableUpdateChecks", "false");
            store.WriteSetting("providers.configured", "[]");
            store.WriteSetting("project.location:pr-filter", root.FullName);
            var thread = store.CreateThread("pr-filter", "Fixture", "PR filter", Selection);
            var vm = new MainWindowViewModel(store) { ActiveThread = thread };
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
            var reads = 0;
            var machine = new ProjectMachine("fixture", (directory, command, args, _, _, _) =>
            {
                Require(directory == root.FullName, "only the dedicated offline checks fixture may be read");
                if (command == "git" && args.SequenceEqual(["remote", "-v"]))
                    return Task.FromResult((0, "origin https://github.com/fixture/repo.git (fetch)", ""));
                if (command == "git") return Task.FromResult((1, "", ""));
                Require(command == "gh" && args.Take(2).SequenceEqual(["pr", "list"]) &&
                    args.TakeLast(2).SequenceEqual(["--repo", "github.com/fixture/repo"]),
                    "only the exact offline checks snapshot is permitted");
                Interlocked.Increment(ref reads);
                return Task.FromResult((0, snapshot, ""));
            });
            typeof(MainWindowViewModel).GetField("_inspectorGitHub", hidden)!
                .SetValue(vm, new GitHubSourceControlService(machine));
            var panel = new RightPanelTabs { DataContext = vm };
            var window = new Window { Width = 690, Height = 590, Content = panel };
            try
            {
                window.Show();
                window.Activate();
                vm.SelectInspectorTabCommand.Execute("PR");
                WaitFor(() => Volatile.Read(ref reads) > 0 && vm.IsRightPanelOpen && vm.IsPullRequestTab &&
                    vm.InspectorRecentPullRequests.Count == 4 && vm.SelectedPullRequest is { Number: 1 },
                    "the actual initial PR read projects all four anonymous check outcomes");
                var loaded = vm.InspectorRecentPullRequests.ToArray();
                Button? back = null;
                WaitFor(() => (back = panel.GetVisualDescendants().OfType<Button>().SingleOrDefault(button =>
                    button.IsEffectivelyVisible && ReferenceEquals(button.Command, vm.BackToPullRequestListCommand))) is not null &&
                    back.Bounds.Width > 0 && back.Bounds.Height > 0, "the default PR detail offers its actual Back button");
                Click(window, back!);
                WaitFor(() => vm.IsPullRequestListVisible && Rows().Length == 4,
                    "physical Back mounts the ranked check rows before testing their filter");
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
        finally
        {
            Environment.SetEnvironmentVariable("GH_REPO", ghRepo);
            Environment.SetEnvironmentVariable("GH_HOST", ghHost);
            root.Delete(recursive: true);
        }
    }
}
