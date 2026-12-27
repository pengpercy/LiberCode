using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using LiberCode.Core.Integrations;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativePrQuotedNumber()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string project = "fixture-pr-quoted-number";
        const string draft = "independent untouched draft";
        const string quoted = "\"4089\"";
        var root = Directory.CreateTempSubdirectory("lc-pr-quoted-number-");
        try
        {
            var database = Path.Combine(root.FullName, "fixture.db");
            using var store = new SqliteOrchestrationEngine(database);
            store.WriteSetting("providers.enableUpdateChecks", "false");
            store.WriteSetting("providers.configured", "[]");
            store.WriteSetting("project.location:" + project, root.FullName);
            var thread = store.CreateThread(project, "Fixture", "PR quoted number", Selection);
            store.WriteComposerDraft(thread.ThreadId, draft);
            using var observer = SqliteOrchestrationEngine.OpenCurrentSchema(database);
            var vm = new MainWindowViewModel(store) { ActiveThread = thread };
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(vm.Settings, null);
            vm.IsRightPanelOpen = true;
            // Same harmless passive preloaded native list route used by the
            // existing ranking/author/label fixtures. No live PR refresh.
            typeof(MainWindowViewModel).GetField("_activeRightPanelTab", hidden)!.SetValue(vm, "PR");
            var loaded = PullRequestListProjection.Rank([
                Item(4089, "Ordinary update", 1),
                Item(40890, "New branch", 4),
                Item(1, "Fix 4089 information", 3),
                Item(2, "fix", 2),
                Item(3, "Literal \"fix\" label", 5),
            ]).Select(row => new PullRequestItemViewModel(row)).ToArray();
            foreach (var row in loaded) vm.InspectorRecentPullRequests.Add(row);
            var panel = new RightPanelTabs { DataContext = vm };
            var window = new Window { Width = 760, Height = 880, Content = panel };
            try
            {
                window.Show(); window.Activate(); Pump(260);
                var input = panel.FindControl<TextBox>("PrListQuery")!;
                var list = input.FindAncestorOfType<ScrollViewer>()!;
                Require(window.IsActive && vm.IsPullRequestListVisible && input.IsEffectivelyVisible &&
                    Rows().SequenceEqual(loaded) && Durable(), "actual native PR list mounts all exact initially loaded rows");
                var point = Center(input, window);
                Require(window.InputHitTest(point) is Visual hit &&
                    (ReferenceEquals(hit, input) || input.IsVisualAncestorOf(hit)), "the real local PR query owns pointer hit");
                window.MouseDown(point, MouseButton.Left); window.MouseUp(point, MouseButton.Left); Pump(60);
                Require(input.IsFocused, "the physical local PR query owns keyboard focus");
                SetQuery("fix");
                Console.WriteLine($"Native quoted PR actual raw [{input.Text}], model [{string.Join(",", vm.VisibleInspectorPullRequests.Select(row => row.Number))}], mounted [{string.Join(",", Rows().Select(row => row.Number))}].");
                Require(Rows().SequenceEqual(Expect(2, 3, 1)) && vm.VisibleInspectorPullRequests.SequenceEqual(Expect(2, 3, 1)),
                    "original frozen plain fix text ranks exact title before matching newer titles");
                SetQuery("4089");
                Console.WriteLine($"Native quoted PR actual raw [{input.Text}], model [{string.Join(",", vm.VisibleInspectorPullRequests.Select(row => row.Number))}], mounted [{string.Join(",", Rows().Select(row => row.Number))}].");
                Require(Rows().SequenceEqual(Expect(4089, 1, 40890)) && vm.VisibleInspectorPullRequests.SequenceEqual(Expect(4089, 1, 40890)),
                    "native unquoted number ranks the original exact numbered row, title decoy, then numeric substring");
                var unquoted = Rows();
                SetQuery(quoted);
                Console.WriteLine($"Native quoted PR actual raw [{input.Text}], model [{string.Join(",", vm.VisibleInspectorPullRequests.Select(row => row.Number))}], mounted [{string.Join(",", Rows().Select(row => row.Number))}].");
                Require(!vm.FindLoadedPrNumberCommand.CanExecute(null) && vm.PrNumberLookupPreview.Length == 0 && Durable(),
                    "raw quoted query does not authorize canonical loaded or unloaded number resolution");
                Console.WriteLine("Native quoted PR query preflight: exact physical plain fix and 4089 ranking, quoted original input preserved with no number action.");
                Require(Rows().SequenceEqual(unquoted) && vm.VisibleInspectorPullRequests.SequenceEqual(unquoted),
                    "native quoted PR query red: whole quoted ASCII digits must retain the same local filter ranking as their unquoted text");

                // Production local text filtering still treats all other
                // quotes literally, rather than adding a qualifier parser.
                SetQuery("\"fix\"");
                Require(Rows().SequenceEqual(Expect(3)), "quoted nonnumeric text still matches the exact literal quote spelling only");
                foreach (var invalid in new[] { "\"4089", "4089\"", "\"4089 4090\"", "\"４０８９\"",
                    "\"4089\" label:missing", "\"4089\" extra", "\"#4089\"", "\"\"", "\"-4089\"" })
                {
                    SetQuery(invalid);
                    Require(Rows().Length == 0 && !vm.FindLoadedPrNumberCommand.CanExecute(null) &&
                        vm.PrNumberLookupPreview.Length == 0, "malformed, non-ASCII, compound or qualified query does not gain quoted-number behavior");
                }
                var route = "github.com/sample/repository";
                Require(LocalPullRequestNumberResolution.Resolve(route, "4089") is { Number: 4089 } &&
                    LocalPullRequestNumberResolution.Resolve(route, quoted) is null,
                    "same existing canonical resolver accepts unquoted digits only even with a verified route");
                SetQuery(quoted);
                Require(Rows().SequenceEqual(unquoted) && input.Text == quoted && vm.PullRequestQuery == quoted && Durable(),
                    "revisiting retains exact raw quoted value, original row objects and independent draft without a number action");
                SetQuery(" ");
                Require(Rows().SequenceEqual(loaded) && vm.VisibleInspectorPullRequests.SequenceEqual(loaded) && Durable(),
                    "cleared filter restores source list without any selection or durable changes");
                Console.WriteLine("Native quoted PR query accepted: whole quoted ASCII digits match the unquoted original ranking; malformed and literal quotes, raw query and no canonical actions preserved.");

                bool Durable() => vm.ActiveThread?.ThreadId == thread.ThreadId && vm.ComposerText == draft &&
                    observer.ReadComposerDraft(thread.ThreadId) == draft && observer.GetThread(thread.ThreadId)!.Turns.Count == 0 &&
                    observer.ReadComposerQueue().Count == 0 && vm.SelectedPullRequest is null &&
                    vm.InspectorRecentPullRequests.SequenceEqual(loaded);
                PullRequestItemViewModel[] Expect(params int[] numbers) =>
                    numbers.Select(number => loaded.Single(row => row.Number == number)).ToArray();
                PullRequestItemViewModel[] Rows() => list.GetVisualDescendants().OfType<Button>().Where(button =>
                    button.IsEffectivelyVisible && ReferenceEquals(button.Command, vm.SelectPullRequestCommand) &&
                    button.CommandParameter is PullRequestItemViewModel).Select(button => (PullRequestItemViewModel)button.CommandParameter!).ToArray();
                void SetQuery(string text)
                {
                    Require(input.IsFocused, "native loaded PR filter still owns keyboard focus");
                    input.SelectAll(); window.KeyTextInput(text); Pump(150);
                    Require(input.Text == text && vm.PullRequestQuery == text && Durable(),
                        "actual typed raw query and original native source/draft remain exact");
                }
            }
            finally
            {
                window.Close();
                typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(vm, null);
            }
        }
        finally { root.Delete(recursive: true); }

        static PullRequestDetail Item(int number, string title, int updatedDay) =>
            new(number, title, "OPEN", "", "sample/repository", "feat/local-topic", "main", "",
                1, 0, 1, "", new DateTimeOffset(2026, 8, updatedDay, 0, 0, 0, TimeSpan.Zero));
    }
}
