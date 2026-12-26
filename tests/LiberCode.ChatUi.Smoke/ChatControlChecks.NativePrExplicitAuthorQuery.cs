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
    // Frozen pullRequestQuery.test.ts:24 scalar qualifier, explicit author only.
    internal static void NativePrExplicitAuthorQuery()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string project = "fixture-pr-explicit-author", draft = "independent original draft";
        const string query = "author:octocat Fix the parser";
        var root = Directory.CreateTempSubdirectory("lc-pr-explicit-author-");
        try
        {
            var database = Path.Combine(root.FullName, "fixture.db");
            using var store = new SqliteOrchestrationEngine(database);
            store.WriteSetting("providers.enableUpdateChecks", "false");
            store.WriteSetting("providers.configured", "[]");
            store.WriteSetting("project.location:" + project, root.FullName);
            var thread = store.CreateThread(project, "Fixture", "PR explicit author", Selection);
            store.WriteComposerDraft(thread.ThreadId, draft);
            using var observer = SqliteOrchestrationEngine.OpenCurrentSchema(database);
            var vm = new MainWindowViewModel(store) { ActiveThread = thread };
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
            vm.IsRightPanelOpen = true;
            typeof(MainWindowViewModel).GetField("_activeRightPanelTab", hidden)!.SetValue(vm, "PR");
            // The production filter receives already-loaded passive DTOs only.
            // Empty author mirrors the offline or missing login projection.
            var loaded = PullRequestListProjection.Rank([
                Item(1, "Fix the parser", "octocat", ["needs design"]),
                Item(2, "Fix the parser", "OctoCat", ["needs design", "wip"]),
                Item(3, "Fix the parser", "octocat-dev", ["needs design"]),
                Item(4, "author:octocat Fix the parser", "", []),
                Item(5, "Other work", "octocat", ["needs design"]),
                Item(6, "Fix the parser", "octocat ", ["needs design"]),
                Item(7, "author:me Fix the parser", "me", []),
                Item(8, "author:@me Fix the parser", "bob", []),
                Item(9, "Fix the parser", "octocat", null),
            ]).Select(row => new PullRequestItemViewModel(row)).ToArray();
            foreach (var row in loaded) vm.InspectorRecentPullRequests.Add(row);
            var panel = new RightPanelTabs { DataContext = vm };
            var window = new Window { Width = 760, Height = 880, Content = panel };
            try
            {
                window.Show(); window.Activate(); Pump(260);
                var input = panel.FindControl<TextBox>("PrListQuery")!;
                var list = input.FindAncestorOfType<ScrollViewer>()!;
                Require(list is not null && window.IsActive && vm.IsPullRequestListVisible && input.IsEffectivelyVisible &&
                    loaded.Select(row => row.Number).SequenceEqual([9, 8, 7, 6, 5, 4, 3, 2, 1]) &&
                    Rows().SequenceEqual(loaded) && Durable(),
                    "actual passive native PR list mounts nine original exact rows and durable owned draft");
                var point = Center(input, window);
                Require(window.InputHitTest(point) is Visual target && (ReferenceEquals(target, input) || input.IsVisualAncestorOf(target)),
                    "the actual PR query owns the physical pointer hit");
                window.MouseDown(point, MouseButton.Left); window.MouseUp(point, MouseButton.Left); Pump(60);
                Require(input.IsFocused, "actual native PR query receives physical focus");
                SetQuery(query);
                Console.WriteLine("native PR explicit author preflight: actual owned mounted rows, real physical query, original passive source and durable draft");
                if (Rows().Select(row => row.Number).SequenceEqual([4]))
                    Console.WriteLine("native PR explicit author old outcome: title-only decoy appears without any actual author match");
                Require(Rows().SequenceEqual(Expect(9, 2, 1)),
                    "native PR explicit author red: exact observed login and residual title must select original author rows, not title-only decoy");

                SetQuery("AuThOr:OCTOCAT");
                Require(Rows().SequenceEqual(Expect(9, 5, 2, 1)), "case-insensitive explicit ASCII login, no prefix or padded/absent author match");
                const string combined = "author:octocat label:\"needs design\" -label:wip Fix the parser";
                SetQuery(combined);
                Require(Rows().SequenceEqual(Expect(1)), "actual typed author intersects quoted label, negative label and residual text; unknown label metadata refuses");
                var selected = Rows().Single();
                var hit = ResultButtons().Single(button => ReferenceEquals(button.CommandParameter, selected));
                Press(hit);
                WaitFor(() => ReferenceEquals(vm.SelectedPullRequest, selected) && vm.IsPullRequestDetailVisible,
                    "physical selected filtered result opens exact original passive PR locally");
                var back = panel.GetVisualDescendants().OfType<Button>().Single(button => button.IsEffectivelyVisible &&
                    ReferenceEquals(button.Command, vm.BackToPullRequestListCommand));
                Press(back);
                WaitFor(() => vm.IsPullRequestListVisible && input.IsEffectivelyVisible && input.Text == combined && Rows().SequenceEqual(Expect(1)),
                    "physical return preserves exact query and original owned rows");
                Require(input.IsFocused || input.Focus(), "actual native input focus restored after local detail");
                foreach (var invalid in new[] { "author:@me", "author:me", "author:ME", "author:", "author:octocat author:bob",
                    "-author:octocat", "author:\"octocat\"", "author:octocat--dev", "author:öctocat", "author:unknown-login" })
                {
                    SetQuery(invalid);
                    Require(Rows().Length == 0 && vm.VisibleInspectorPullRequests.Count == 0,
                        "unsupported/ambiguous/account-relative or absent author cannot become a matching title or identity");
                }
                // The mounted box caps text at 160 characters. Exercise the
                // same production parser directly for longer programmatic
                // values, without claiming the UI accepts those keystrokes.
                var longLiteral = new string('x', 161);
                foreach (var overlong in new[] { "author:octocat " + longLiteral,
                    longLiteral + " AUTHOR:octocat", "\"author:octocat\" " + longLiteral })
                    Require(!new PullRequestListQuery(overlong).Matches(Item(10, overlong, "", [])),
                        "overlong explicit/ambiguous author spelling never regresses to title-only matching");
                Require(new PullRequestListQuery(longLiteral).Matches(Item(10, longLiteral, "", [])),
                    "unrelated overlong literal query keeps old title-only behavior");
                SetQuery("label:\"needs design\" -label:wip Fix the parser");
                Require(Rows().SequenceEqual(Expect(6, 3, 1)), "existing label-only policy and exact residual title ranking remain unchanged");
                SetQuery(" ");
                Require(Rows().SequenceEqual(loaded) && vm.VisibleInspectorPullRequests.SequenceEqual(loaded) &&
                    vm.SelectedPullRequest is null && Durable(), "clear restores original list and preserves conversation/source without fetch or dispatch");
                Console.WriteLine("native PR explicit author accepted: real exact login rows, residual and label intersection, malformed/account-relative/absent refusals, physical detail return and original source/draft");

                bool Durable() => vm.ActiveThread?.ThreadId == thread.ThreadId && vm.ComposerText == draft &&
                    observer.ReadComposerDraft(thread.ThreadId) == draft && observer.GetThread(thread.ThreadId)!.Turns.Count == 0 &&
                    observer.ReadComposerQueue().Count == 0 && vm.InspectorRecentPullRequests.SequenceEqual(loaded);
                PullRequestItemViewModel[] Expect(params int[] numbers) => numbers.Select(n => loaded.Single(row => row.Number == n)).ToArray();
                Button[] ResultButtons() => list.GetVisualDescendants().OfType<Button>().Where(button => button.IsEffectivelyVisible &&
                    ReferenceEquals(button.Command, vm.SelectPullRequestCommand) && button.CommandParameter is PullRequestItemViewModel).ToArray();
                PullRequestItemViewModel[] Rows() => ResultButtons().Select(button => (PullRequestItemViewModel)button.CommandParameter!).ToArray();
                void SetQuery(string text)
                {
                    Require(input.IsFocused, "native PR query still owns focus");
                    input.SelectAll(); window.KeyTextInput(text); Pump(150);
                    Require(input.Text == text && vm.PullRequestQuery == text && Durable(), "actual typed original query and native source/draft remain exact");
                }
                void Press(Button button)
                {
                    button.BringIntoView();
                    WaitFor(() => button.IsEffectivelyVisible && button.IsEffectivelyEnabled && button.IsArrangeValid &&
                        button.Bounds.Width > 0 && button.Bounds.Height > 0 && window.InputHitTest(Center(button, window)) is Visual hit &&
                        (ReferenceEquals(hit, button) || button.IsVisualAncestorOf(hit)), "exact local PR button owns the physical mouse point");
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

        static PullRequestDetail Item(int number, string title, string author, IReadOnlyList<string>? labels) =>
            new(number, title, "OPEN", "", "fixture/repository", $"feat/test-{number}", "main", author,
                1, 0, 1, "", new DateTimeOffset(2026, 8, number, 0, 0, 0, TimeSpan.Zero), Labels: labels);
    }
}
