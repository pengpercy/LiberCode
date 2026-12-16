using System.Reflection;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.VisualTree;
using LiberCode.Core.Integrations;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativePrLabelQuery()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string query = "label:\"needs design\" -label:wip Fix the parser";
        var root = Directory.CreateTempSubdirectory("lc-pr-label-query-");
        try
        {
            using var store = new SqliteOrchestrationEngine(Path.Combine(root.FullName, "fixture.db"));
            store.WriteSetting("providers.enableUpdateChecks", "false");
            store.WriteSetting("providers.configured", "[]");
            store.WriteSetting("project.location:fixture-pr-labels", root.FullName);
            var thread = store.CreateThread("fixture-pr-labels", "Fixture", "PR label query", Selection);
            var vm = new MainWindowViewModel(store) { ActiveThread = thread };
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
            typeof(MainWindowViewModel).GetField("_activeRightPanelTab", hidden)!.SetValue(vm, "PR");
            vm.IsRightPanelOpen = true;
            // Fixture DTOs are the already loaded local rows. No account, avatar, backend, or remote query.
            var loaded = PullRequestListProjection.Rank([
                Item(1, "Fix the parser", ["needs design", "review"]),
                Item(2, "Fix the parser", ["needs design", "wip"]),
                Item(3, "Fix the parser", ["needs", "design"]),
                Item(4, "Rewrite the renderer", ["needs design"]),
                Item(5, "Fix the parser", null),
                Item(6, "Fix the parser", ["needs design review"]),
            ]).Select(row => new PullRequestItemViewModel(row)).ToArray();
            foreach (var row in loaded) vm.InspectorRecentPullRequests.Add(row);
            var panel = new RightPanelTabs { DataContext = vm };
            var window = new Window { Width = 760, Height = 880, Content = panel };
            try
            {
                window.Show();
                Pump(260);
                var input = panel.FindControl<TextBox>("PrListQuery")!;
                Require(vm.IsPullRequestListVisible && loaded.Select(item => item.Number).SequenceEqual([6, 5, 4, 3, 2, 1]) &&
                    Rows().SequenceEqual(loaded) && input.IsEffectivelyVisible && input.Focus(),
                    "six real mounted anonymous PR rows exist in original order before typing");
                window.KeyTextInput(query);
                Pump(150);
                Require(input.Text == query && vm.PullRequestQuery == query && vm.InspectorRecentPullRequests.SequenceEqual(loaded),
                    "real text input preserves the upstream query and does not replace the source rows");
                var found = Rows();
                Console.WriteLine($"PR typed label query: six original mounted rows; exact query bound; results=[{string.Join(",", found.Select(row => row.Number))}]");
                Require(found.Length == 1 && ReferenceEquals(found[0], loaded[^1]),
                    "typed quoted label, negated label and remaining free text must intersect to the original PR #1");
                input.SelectAll();
                window.KeyTextInput(" ");
                Pump(130);
                Require(string.IsNullOrWhiteSpace(input.Text) && Rows().SequenceEqual(loaded) &&
                    vm.InspectorRecentPullRequests.SequenceEqual(loaded) && vm.SelectedPullRequest is null &&
                    vm.ActiveThread?.ThreadId == thread.ThreadId && store.GetThread(thread.ThreadId)!.Turns.Count == 0,
                    "clearing search restores all original mounted rows and leaves the source and conversation unchanged");
                Console.WriteLine("PR typed label query: exact quoted-plus-negative filter yielded only PR #1; clear restored six original rows.");

                PullRequestItemViewModel[] Rows() => panel.GetVisualDescendants().OfType<Button>()
                    .Where(b => b.IsEffectivelyVisible && ReferenceEquals(b.Command, vm.SelectPullRequestCommand) &&
                        b.CommandParameter is PullRequestItemViewModel)
                    .Select(b => (PullRequestItemViewModel)b.CommandParameter!).ToArray();
            }
            finally
            {
                window.Close();
                typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
            }
        }
        finally { root.Delete(recursive: true); }

        static PullRequestDetail Item(int number, string title, IReadOnlyList<string>? labels) =>
            new(number, title, "OPEN", "", "fixture/repository", $"feat/test-{number}", "main", "",
                1, 0, 1, "", new DateTimeOffset(2026, 8, number, 0, 0, 0, TimeSpan.Zero), Labels: labels);
    }
}
