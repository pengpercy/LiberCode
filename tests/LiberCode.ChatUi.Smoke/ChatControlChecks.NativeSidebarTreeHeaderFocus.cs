using System.Reflection;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using LiberCode.Contracts;
using LiberCode.Controls;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeSidebarTreeHeaderFocus()
    {
        // Frozen sidebarTree.browser.test.ts:37 (a452e6a14339ce99): all visible
        // tree rows, not just leaf conversations. Native nonempty shelf disclosures
        // stand for the upstream SidebarListMarkers.tsx data-sidebar-row headers.
        var seed = new InMemoryOrchestrationEngine().CreateThread("local", "Fixture", "Current", Selection);
        var active = seed with { ThreadId = "active-tree" };
        var store = new InMemoryOrchestrationEngine([
            active,
            active with { ThreadId = "running-tree-a", Title = "Running A", Status = ThreadStatus.Running },
            active with { ThreadId = "running-tree-b", Title = "Running B", Status = ThreadStatus.Running },
            active with { ThreadId = "settled-tree-a", Title = "Settled A", IsSettled = true },
            active with { ThreadId = "settled-tree-b", Title = "Settled B", IsSettled = true }
        ]);
        const string draft = "Retain unsent text during tree traversal";
        var vm = new MainWindowViewModel(store, staticPreview: true)
        {
            ActiveThread = active, IsRunningSectionOpen = false, IsSettledSectionOpen = true, ComposerText = draft
        };
        var sidebar = new WorkspaceSidebar { DataContext = vm };
        var window = new Window { Width = 430, Height = 790, Content = sidebar };
        try
        {
            window.Show();
            window.Activate();
            Pump(280);
            var running = sidebar.FindControl<ToggleButton>("RunningShelfHeader")!;
            var settled = sidebar.FindControl<ToggleButton>("SettledShelfHeader")!;
            var activeRow = Row(active.ThreadId);
            Require(vm.VisibleRecentThreads.Count == 1 && vm.VisibleRunningThreads.Count == 2 &&
                vm.VisibleSettledThreads.Count == 2 && running.IsEffectivelyVisible && settled.IsEffectivelyVisible &&
                running.IsChecked == false && settled.IsChecked == true,
                "tree header fixture: ordinary active row, actual nonempty folded Running and expanded Settled shelves");
            var firstSettled = Row(vm.VisibleSettledThreads[0].Thread.ThreadId);
            var lastSettled = Row(vm.VisibleSettledThreads[1].Thread.ThreadId);
            Require(new Button[] { activeRow, running, settled, firstSettled, lastSettled }.All(button =>
                button.IsEffectivelyVisible && button.IsEffectivelyEnabled && button.Focusable && button.IsTabStop) &&
                !sidebar.GetVisualDescendants().OfType<Button>().Any(button =>
                    button.DataContext is ThreadRow row && row.Thread.Status == ThreadStatus.Running &&
                    button.Classes.Contains("threadRow") && button.IsEffectivelyVisible &&
                    button.FindAncestorOfType<AnimatedDisclosure>() is not { IsExpanded: false }),
                "tree header fixture: visible nodes are actual enabled Tab stops; folded Running children are excluded");
            var initialThreads = store.ListThreads().OrderBy(thread => thread.ThreadId, StringComparer.Ordinal).ToArray();
            var initialEventCounts = initialThreads.Select(thread => store.GetEvents(thread.ThreadId).Count).ToArray();
            var clicks = 0;
            foreach (var button in new Button[] { activeRow, running, settled, firstSettled, lastSettled })
                button.Click += (_, _) => clicks++;
            Require(activeRow.Focus(NavigationMethod.Tab) && activeRow.IsFocused &&
                vm.ActiveThread?.ThreadId == active.ThreadId && vm.ComposerText == draft,
                "tree header fixture: ordinary active row has real native focus and unsent text remains in its composer");
            Console.WriteLine("Native sidebar tree header preflight: folded Running, expanded Settled, active focus, no hidden running row.");

            Press(Key.Down, PhysicalKey.ArrowDown);
            var firstMove = running.IsFocused;
            Console.WriteLine($"Native sidebar first Down: running={firstMove}, settled={settled.IsFocused}, " +
                $"firstSettled={firstSettled.IsFocused}, clicks={clicks}.");
            Require(firstMove && clicks == 0,
                "native sidebar tree header red: Down from the active conversation reaches folded nonempty Running header without opening it");
            Press(Key.Down, PhysicalKey.ArrowDown);
            Require(settled.IsFocused && clicks == 0,
                "Down from folded Running skips its hidden children and reaches expanded Settled header");
            Press(Key.Down, PhysicalKey.ArrowDown);
            Require(firstSettled.IsFocused && clicks == 0, "Down from Settled header enters its first visible child without activation");
            Press(Key.Up, PhysicalKey.ArrowUp);
            Require(settled.IsFocused && clicks == 0, "Up from first Settled child returns to the preceding header");
            Press(Key.Up, PhysicalKey.ArrowUp);
            Require(running.IsFocused && clicks == 0, "Up traverses the preceding folded sibling header");
            Press(Key.Home, PhysicalKey.Home);
            Require(activeRow.IsFocused && clicks == 0, "Home from a header reaches the first visible tree row");
            Press(Key.Up, PhysicalKey.ArrowUp);
            Require(activeRow.IsFocused && clicks == 0, "Up clamps at the first visible tree row");
            Press(Key.End, PhysicalKey.End);
            Require(lastSettled.IsFocused && clicks == 0, "End reaches the last visible Settled child");
            Press(Key.Down, PhysicalKey.ArrowDown);
            Require(lastSettled.IsFocused && clicks == 0, "Down clamps at the final visible tree row");
            Press(Key.Home, PhysicalKey.Home);
            Require(activeRow.IsFocused && clicks == 0, "Home returns from a settled conversation without opening it");

            Require(running.IsChecked == false && settled.IsChecked == true &&
                !vm.IsRunningSectionOpen && vm.IsSettledSectionOpen && !vm.IsBatchSelection &&
                vm.ActiveThread?.ThreadId == active.ThreadId && vm.ComposerText == draft && clicks == 0 &&
                initialThreads.SequenceEqual(store.ListThreads().OrderBy(thread => thread.ThreadId, StringComparer.Ordinal)) &&
                initialEventCounts.SequenceEqual(initialThreads.Select(thread => store.GetEvents(thread.ThreadId).Count)) &&
                initialThreads.All(thread => thread.Turns.Count == 0),
                "focus-only tree navigation preserves shelf folds, active conversation, unsent text, thread state and orchestration events");
            Console.WriteLine("Native sidebar tree header focus passed: Down/Up cross visible headers, Home/End clamp, no activation or state mutation.");

            Button Row(string id) => sidebar.GetVisualDescendants().OfType<Button>().Single(button =>
                button.IsEffectivelyVisible && button.Classes.Contains("threadRow") &&
                button.DataContext is ThreadRow row && row.Thread.ThreadId == id);
            void Press(Key key, PhysicalKey physical)
            {
                window.KeyPress(key, RawInputModifiers.None, physical, null);
                window.KeyRelease(key, RawInputModifiers.None, physical, null);
                Pump(150);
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
