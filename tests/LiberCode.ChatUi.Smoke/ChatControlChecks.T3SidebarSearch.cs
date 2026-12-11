using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Persistence;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void T3SidebarSearch()
    {
        OlderSettledSidebarSearch();
        var fixture = Directory.CreateTempSubdirectory("libercode-t3-sidebar-");
        try
        {
            using var store = new SqliteOrchestrationEngine(Path.Combine(fixture.FullName, "workspace.db"));
            var exact = Enumerable.Range(0, ThreadSearchQuery.SidebarTitleLimit)
                .Select(_ => store.CreateThread("alpha", "Workspace", "work", Selection)).ToArray();
            store.AppendTurn(exact[0].ThreadId, "work in the listed title", "", Selection);
            var overflow = store.CreateThread("alpha", "Workspace", "Homework notes", Selection);
            store.AppendTurn(overflow.ThreadId, "work from the overflow title", "", Selection);
            var hidden = store.CreateThread("alpha", "Workspace", "work archived", Selection);
            store.AppendTurn(hidden.ThreadId, "work hidden behind archive", "", Selection);
            var outside = store.CreateThread("beta", "Workspace", "work outside current project", Selection);
            store.AppendTurn(outside.ThreadId, "work outside any allowed results", "", Selection);
            store.WriteThreadUiStates([new(hidden.ThreadId, new(false, false, true, null, true, null, null, null))]);

            string childId;
            using (var tasks = new DelegationCoordinator(store, (_, _) =>
                       Task.FromResult(new DelegationResult(DelegatedTaskState.Completed, "done"))))
            {
                var parent = exact[0];
                var child = tasks.Start(new(parent, "fixture-run", fixture.FullName, Selection, "fixture", "work delegated",
                    DelegationIsolation.Shared, parent.RuntimeMode, parent.InteractionMode, WakeParent: false));
                childId = child.ChildThreadId!;
                WaitFor(() => tasks.FindByChild(childId)?.State == DelegatedTaskState.Completed, "local fake child is saved");
                store.AppendTurn(childId, "work hidden behind parent", "", Selection);
            }

            var ordinary = store.CreateThread("alpha", "Workspace", "A discussion", Selection);
            store.AppendTurn(ordinary.ThreadId, "Actual user question", "answer skyplover", Selection);
            var followedUp = store.CreateThread("alpha", "Workspace", "A follow-up", Selection);
            var wake = new LiberCode.Contracts.TurnExecutionInfo(Selection, null, null, IsAgentWake: true);
            store.AppendTurn(followedUp.ThreadId, "synthetic trigger", "answer skyplover", Selection, execution: wake);
            store.AppendTurn(followedUp.ThreadId, "A genuine follow-up", "", Selection);
            var untouched = store.CreateThread("alpha", "Workspace", "A scheduled result", Selection);
            store.AppendTurn(untouched.ThreadId, "synthetic trigger", "answer skyplover", Selection, execution: wake);
            store.AppendTurn(untouched.ThreadId, "another synthetic trigger", "answer skyplover", Selection, execution: wake);

            var vm = new MainWindowViewModel(store) { ActiveThread = exact[0] };
            vm.ToggleProjectFilter(exact[0]);
            var sidebar = new WorkspaceSidebar { DataContext = vm };
            var window = new Window { Width = 450, Height = 750, Content = sidebar };
            window.Show();
            try
            {
                Pump(200);
                var field = sidebar.FindControl<TextBox>("ThreadSearchField")!;
                Require(field.IsEffectivelyVisible, "native sidebar search field is visible");
                field.Focus();
                field.Text = "skyplover";
                WaitFor(() => !vm.IsSearchingMessages && vm.SearchResults.Count == 3, "three native message results settle");
                Require(vm.SearchResults.Take(2).Select(row => row.Row.Thread.ThreadId).ToHashSet()
                    .SetEquals([ordinary.ThreadId, followedUp.ThreadId]) &&
                    vm.SearchResults[2].Row.Thread.ThreadId == untouched.ThreadId,
                    "A matching wake-only thread ranks behind ordinary and user-followed message results.");
                field.Text = "work";
                WaitFor(() => !vm.IsSearchingMessages && vm.SearchResults.Count > 0, "sidebar settles local work query");
                Require(vm.SearchResults.Count == ThreadSearchQuery.SidebarTitleLimit + 1 &&
                    vm.SearchResults.Take(ThreadSearchQuery.SidebarTitleLimit).Select(row => row.Row.Thread.ThreadId).ToHashSet()
                        .SetEquals(exact.Select(row => row.ThreadId)) &&
                    vm.SearchResults[^1].Row.Thread.ThreadId == overflow.ThreadId &&
                    vm.SearchResults[^1].Message?.Snippet.Contains("overflow", StringComparison.Ordinal) == true,
                    "title cap does not hide a real matching message; no duplicates, archive, cross-project or delegated results");
                Press(Key.Up, PhysicalKey.ArrowUp);
                Require(vm.SearchResults[^1].IsHighlighted, "keyboard wraps to overflow message result");
                Press(Key.Enter, PhysicalKey.Enter);
                WaitFor(() => vm.ActiveThread?.ThreadId == overflow.ThreadId && vm.HasThreadFindMatches,
                    "keyboard opens the exact overflow thread at its searchable message");
            }
            finally { window.Close(); }

            void Press(Key key, PhysicalKey physical)
            {
                window.KeyPress(key, RawInputModifiers.None, physical, null);
                window.KeyRelease(key, RawInputModifiers.None, physical, null);
                Pump(60);
            }
        }
        finally { fixture.Delete(recursive: true); }

        Console.WriteLine("Sidebar thread search: title cap / message fallback / project, archived and delegated scope / keyboard open");
    }
}
