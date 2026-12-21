using System.Reflection;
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
            // Mount the panel before selecting the test-only tab so the regular
            // async GitHub refresh does not replace these inert preloaded rows.
            vm.IsRightPanelOpen = true;
            typeof(MainWindowViewModel).GetField("_activeRightPanelTab", hidden)!.SetValue(vm, "PR");
            // Fixture DTOs are the already loaded local rows. No account, avatar, backend, or remote query.
            var loaded = PullRequestListProjection.Rank([
                Item(1, "Fix the parser", ["needs design", "review"]),
                Item(2, "Fix the parser", ["needs design", "wip"]),
                Item(3, "Fix the parser", ["needs", "design"]),
                Item(4, "Rewrite the renderer", ["needs design"]),
                Item(5, "Fix the parser", null),
                Item(6, "Fix the parser", ["needs design review"]),
                Item(7, "Ordinary bug and first alternative", ["bug", "a"]),
                Item(8, "Ordinary bug and second alternative", ["bug", "b"]),
                Item(9, "Alternative without the required label", ["a"]),
                Item(10, "Required label without an alternative", ["bug"]),
                Item(11, "Literal comma label", ["bug", "a,b"]),
            ]).Select(row => new PullRequestItemViewModel(row)).ToArray();
            foreach (var row in loaded) vm.InspectorRecentPullRequests.Add(row);
            var panel = new RightPanelTabs { DataContext = vm };
            var window = new Window { Width = 760, Height = 880, Content = panel };
            try
            {
                window.Show();
                window.Activate();
                Pump(260);
                var input = panel.FindControl<TextBox>("PrListQuery")!;
                var list = input.FindAncestorOfType<ScrollViewer>()!;
                Require(list is not null && vm.IsPullRequestListVisible && input.IsEffectivelyVisible && (input.IsFocused || input.Focus()),
                    "the owned PR list and its real text input are mounted and focusable");
                Require(loaded.Select(item => item.Number).SequenceEqual([11, 10, 9, 8, 7, 6, 5, 4, 3, 2, 1]) &&
                    vm.VisibleInspectorPullRequests.SequenceEqual(loaded),
                    "the initial unfiltered projection retains the eleven original rows");
                window.KeyTextInput(query);
                Pump(150);
                Require(input.Text == query && vm.PullRequestQuery == query && vm.InspectorRecentPullRequests.SequenceEqual(loaded),
                    "real text input preserves the upstream query and does not replace the source rows");
                var found = Rows();
                Console.WriteLine($"PR typed label query: eleven original mounted rows; exact query bound; results=[{string.Join(",", found.Select(row => row.Number))}]");
                Require(found.Length == 1 && ReferenceEquals(found[0], loaded[^1]),
                    "typed quoted label, negated label and remaining free text must intersect to the original PR #1");
                // Frozen 1c912b73147897ef: repeated positive label
                // clauses intersect; comma alternatives within one clause union.
                const string alternatives = "label:bug label:a,b";
                input.SelectAll();
                window.KeyTextInput(alternatives);
                Pump(150);
                var expected = loaded.Where(row => row.Number is 8 or 7).ToArray();
                Console.WriteLine($"PR typed label alternatives: [{string.Join(",", Rows().Select(row => row.Number))}]");
                Require(input.Text == alternatives && vm.PullRequestQuery == alternatives &&
                    expected.Select(row => row.Number).SequenceEqual([8, 7]) &&
                    Rows().SequenceEqual(expected) && vm.InspectorRecentPullRequests.SequenceEqual(loaded),
                    "native label alternatives semantic red: both bug+a and bug+b, not either label alone or the literal comma label, are exact mounted rows");

                var hit = ResultButtons().Single(button => ReferenceEquals(button.CommandParameter, expected[0]));
                Press(hit);
                WaitFor(() => ReferenceEquals(vm.SelectedPullRequest, expected[0]) && vm.IsPullRequestDetailVisible,
                    "the visible filtered row opens that exact original PR detail locally");
                var back = panel.GetVisualDescendants().OfType<Button>().Single(button => button.IsEffectivelyVisible &&
                    ReferenceEquals(button.Command, vm.BackToPullRequestListCommand));
                Press(back);
                WaitFor(() => vm.IsPullRequestListVisible && input.IsEffectivelyVisible && input.Text == alternatives &&
                    Rows().SequenceEqual(expected), "returning restores the same filtered native rows without fetching");
                Require(input.IsFocused || input.Focus(), "the native query is focusable after local detail navigation");
                input.SelectAll();
                window.KeyTextInput(" ");
                Pump(130);
                Require(string.IsNullOrWhiteSpace(input.Text) && vm.VisibleInspectorPullRequests.SequenceEqual(loaded) &&
                    vm.InspectorRecentPullRequests.SequenceEqual(loaded) && vm.SelectedPullRequest is null &&
                    vm.ActiveThread?.ThreadId == thread.ThreadId && store.GetThread(thread.ThreadId)!.Turns.Count == 0,
                    "clearing search restores all original mounted rows and leaves the source and conversation unchanged");
                Console.WriteLine("PR typed label query: quoted-plus-negative filtering, exact comma alternatives, original row detail and clear.");

                Button[] ResultButtons() => list.GetVisualDescendants().OfType<Button>()
                    .Where(b => b.IsEffectivelyVisible && ReferenceEquals(b.Command, vm.SelectPullRequestCommand) &&
                        b.CommandParameter is PullRequestItemViewModel).ToArray();
                PullRequestItemViewModel[] Rows() => ResultButtons()
                    .Select(b => (PullRequestItemViewModel)b.CommandParameter!).ToArray();
                void Press(Button button)
                {
                    button.BringIntoView();
                    WaitFor(() => button.IsEffectivelyVisible && button.IsEffectivelyEnabled &&
                        button.IsArrangeValid && button.Bounds.Width > 0 && button.Bounds.Height > 0 &&
                        window.InputHitTest(Center(button, window)) is Avalonia.Visual hit &&
                        (ReferenceEquals(hit, button) || button.IsVisualAncestorOf(hit)),
                        "the exact local PR button owns the physical mouse point");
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

        static PullRequestDetail Item(int number, string title, IReadOnlyList<string>? labels) =>
            new(number, title, "OPEN", "", "fixture/repository", $"feat/test-{number}", "main", "",
                1, 0, 1, "", new DateTimeOffset(2026, 8, number, 0, 0, 0, TimeSpan.Zero), Labels: labels);
    }
}
