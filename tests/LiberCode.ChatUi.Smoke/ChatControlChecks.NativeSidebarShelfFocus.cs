using System.Reflection;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeSidebarShelfFocus()
    {
        // sidebarTree.browser.test.ts:58 applied to the native Running and Settled shelves.
        var active = new InMemoryOrchestrationEngine().CreateThread("local", "Fixture", "Current", Selection);
        var store = new InMemoryOrchestrationEngine([
            active,
            active with { ThreadId = "running-a", Title = "Running A", Status = ThreadStatus.Running },
            active with { ThreadId = "running-b", Title = "Running B", Status = ThreadStatus.Running },
            active with { ThreadId = "settled-a", Title = "Settled A", IsSettled = true },
            active with { ThreadId = "settled-b", Title = "Settled B", IsSettled = true }
        ]);
        const string draft = "Unsent while browsing";
        var vm = new MainWindowViewModel(store, staticPreview: true)
        {
            ActiveThread = active, IsRunningSectionOpen = false, IsSettledSectionOpen = true, ComposerText = draft
        };
        var sidebar = new WorkspaceSidebar { DataContext = vm };
        var window = new Window { Width = 390, Height = 790, Content = sidebar };
        try
        {
            window.Show();
            Pump(260);
            var headers = sidebar.GetVisualDescendants().OfType<ToggleButton>()
                .Where(button => button.Classes.Contains("shelfDisclosure") && button.IsEffectivelyVisible).ToArray();
            Require(headers.Length == 2 && vm.VisibleRunningThreads.Count == 2 && vm.VisibleSettledThreads.Count == 2 &&
                headers[0].IsChecked == false && headers[1].IsChecked == true &&
                headers.All(header => header.IsTabStop) && headers[0].Focus(NavigationMethod.Tab) && headers[0].IsFocused,
                "the native sidebar has a focused folded Running header alongside an open Settled shelf");
            var clicks = 0;
            foreach (var row in sidebar.GetVisualDescendants().OfType<Button>().Where(b => b.Classes.Contains("threadRow")))
                row.Click += (_, _) => clicks++;

            Press(Key.Right);
            Console.WriteLine($"Running Right: expanded={vm.IsRunningSectionOpen} focused={headers[0].IsFocused} clicks={clicks}.");
            Require(vm.IsRunningSectionOpen && headers[0].IsChecked == true && headers[0].IsFocused && vm.IsSettledSectionOpen,
                "first Right expands the focused Running shelf without entering it or closing Settled");
            CheckGroup(0, vm.VisibleRunningThreads);
            Require(!vm.IsRunningSectionOpen && vm.IsSettledSectionOpen, "collapsing Running preserves its open peer");

            Click(window, headers[0]);
            Require(vm.IsRunningSectionOpen && headers[1].Focus(NavigationMethod.Tab),
                "ordinary pointer disclosure remains bound and the other header can own focus");
            Press(Key.Left);
            Require(!vm.IsSettledSectionOpen && vm.IsRunningSectionOpen && headers[1].IsFocused,
                "Left closes only the focused Settled shelf");
            Press(Key.Right);
            Require(vm.IsSettledSectionOpen && vm.IsRunningSectionOpen && headers[1].IsFocused,
                "Right opens Settled without entering its first child yet");
            CheckGroup(1, vm.VisibleSettledThreads);
            Require(vm.IsRunningSectionOpen && !vm.IsSettledSectionOpen && clicks == 0 &&
                vm.ActiveThread?.ThreadId == active.ThreadId && vm.ComposerText == draft &&
                !vm.IsBatchSelection && store.ListThreads().All(thread => thread.Turns.Count == 0),
                "browsing both shelves never activates a conversation, sends, selects or replaces the draft");
            Console.WriteLine("Running and Settled: expand, enter first, move down, return to exact parent, collapse; draft retained.");

            void CheckGroup(int index, IReadOnlyList<ThreadRow> rows)
            {
                var header = headers[index];
                Button Child(int at) => sidebar.GetVisualDescendants().OfType<Button>().Single(button =>
                    button.IsEffectivelyVisible && button.Classes.Contains("threadRow") &&
                    button.DataContext is ThreadRow item && item.Thread.ThreadId == rows[at].Thread.ThreadId);
                Press(Key.Right);
                Require(Child(0).IsFocused && Child(0).IsTabStop && header.IsChecked == true,
                    "second Right enters the first visible child in this exact shelf");
                Press(Key.Down);
                Require(Child(1).IsFocused, "Down still traverses the expanded conversation rows");
                Press(Key.Left);
                Require(header.IsFocused && header.IsChecked == true, "Left on a child returns to its parent without collapsing it");
                Press(Key.Left);
                Require(header.IsFocused && header.IsChecked == false, "Left on the parent collapses its own shelf");
            }

            void Press(Key key)
            {
                window.KeyPress(key, RawInputModifiers.None, default, null);
                window.KeyRelease(key, RawInputModifiers.None, default, null);
                Pump(250);
            }
        }
        finally
        {
            window.Close();
            typeof(MainWindowViewModel).GetMethod("CloseOrchestration", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(vm, null);
        }
    }
}
