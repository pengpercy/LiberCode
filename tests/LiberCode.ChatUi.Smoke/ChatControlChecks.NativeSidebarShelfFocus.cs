using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Interactivity;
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
        NativeSidebarSnoozedShelf();
    }

    // Frozen threadListV2.test.ts:360. Read the rendered positions, not just the model order.
    private static void NativeSidebarSnoozedShelf()
    {
        var seed = new InMemoryOrchestrationEngine().CreateThread("local", "Fixture", "Active", Selection);
        // This fixture measures the visible viewport, not sorting for equal activity timestamps.
        // Keep the asserted row first when the two snoozed rows return to Recent.
        var active = seed with { ThreadId = "active", LastActivityAt = seed.LastActivityAt?.AddSeconds(1) };
        var later = seed with { ThreadId = "later", Title = "Wakes later" };
        var sooner = seed with { ThreadId = "sooner", Title = "Wakes sooner" };
        var settled = seed with { ThreadId = "settled", Title = "Settled", IsSettled = true };
        var store = new InMemoryOrchestrationEngine([active, settled, later, sooner]);
        var vm = new MainWindowViewModel(store, staticPreview: true)
        {
            ActiveThread = active, IsSettledSectionOpen = true, ComposerText = "Unsent"
        };
        // In-memory enumeration is unordered. Force the opposite of wake order.
        vm.Threads.Move(vm.Threads.IndexOf(later), 0);
        var now = DateTimeOffset.UtcNow;
        vm.Snooze(later, now.AddDays(2));
        vm.Snooze(sooner, now.AddDays(1));
        var sidebar = new WorkspaceSidebar { DataContext = vm };
        var window = new Window { Width = 390, Height = 790, Content = sidebar };
        try
        {
            window.Show();
            Pump(260);
            var header = sidebar.FindControl<ToggleButton>("SnoozedShelfHeader");
            Require(header is { IsEffectivelyVisible: true, IsChecked: false } &&
                Ids().SequenceEqual(["active", "settled"]),
                "native sidebar folds future snoozes out of active rows without hiding settled rows");
            var toggle = header!;
            Click(window, toggle, 260);
            var shelf = sidebar.FindControl<ItemsControl>("SnoozedShelfRows")!;
            var rows = Rows();
            Require(toggle.IsChecked == true && Ids().SequenceEqual(["active", "sooner", "later", "settled"]) &&
                rows.Select(row => shelf.IsVisualAncestorOf(row)).SequenceEqual([false, true, true, false]) &&
                rows.Count(row => Center(row, window).Y < Center(toggle, window).Y) == 1 &&
                toggle.GetVisualDescendants().OfType<TextBlock>().Any(text => text.IsEffectivelyVisible && text.Text == "2"),
                "expanded Snoozed appears at index one and contains exactly two rows in increasing wake order");
            Require(toggle.Focus(NavigationMethod.Tab), "Snoozed header takes keyboard focus");
            Press(Key.Right);
            Require(Rows()[1].IsFocused, "Right enters the earliest wake");
            Press(Key.Left);
            Require(toggle.IsFocused && vm.ActiveThread?.ThreadId == active.ThreadId && vm.ComposerText == "Unsent",
                "Left returns to the Snoozed header without navigating or discarding a draft");
            Click(window, Rows()[1], 260);
            Require(vm.ActiveThread?.ThreadId == sooner.ThreadId && vm.IsSnoozed(sooner),
                "opening the earlier snooze does not implicitly wake it");
            Click(window, toggle, 260);
            Require(toggle.IsChecked == false && Ids().SequenceEqual(["active", "sooner", "settled"]),
                "the open conversation remains reachable in the folded shelf");
            var selected = Rows().Single(button => Id(button) == "sooner");
            var wake = selected.GetVisualAncestors().OfType<Grid>().First(grid => grid.Classes.Contains("settled"))
                .Children.OfType<Button>().Single(button => button.Classes.Contains("undoSettle"));
            bool CaptionVisible() => selected.GetVisualDescendants().OfType<TextBlock>()
                .Any(block => block.Classes.Contains("settledAge") && block.IsEffectivelyVisible);
            Require(!wake.IsEffectivelyVisible && CaptionVisible(), "the resting row shows its caption instead of Wake");
            wake.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Require(vm.IsSnoozed(sooner), "a hidden action cannot wake the selected snooze");
            window.MouseMove(Center(selected, window));
            WaitFor(() => wake.IsEffectivelyVisible && wake.Bounds.Width > 0 && !CaptionVisible() &&
                window.InputHitTest(Center(wake, window)) is Visual hit && (hit == wake || wake.IsVisualAncestorOf(hit)),
                "the folded selection offers a hit-testable Wake instead of an overlapping caption");
            var owner = (ThreadRow)wake.DataContext!;
            wake.DataContext = null;
            wake.DataContext = owner with { };
            Require(wake.IsEffectivelyVisible && Equals(wake.DataContext, owner) && !ReferenceEquals(wake.DataContext, owner),
                "the stale action has a distinct but value-equal row");
            wake.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Require(vm.IsSnoozed(sooner), "a value-equal recycled row cannot wake the mounted conversation");
            wake.DataContext = null;
            wake.ClearValue(StyledElement.DataContextProperty);
            Require(ReferenceEquals(wake.DataContext, owner), "the exact mounted owner is restored");
            Click(window, wake, 250);
            Require(!vm.IsSnoozed(sooner) && vm.IsSnoozed(later) &&
                !shelf.IsVisualAncestorOf(Rows().Single(button => Id(button) == "sooner")),
                "waking one moves only that conversation out of the shelf");

            const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
            var deadlines = (Dictionary<string, DateTimeOffset>)typeof(MainWindowViewModel)
                .GetField("_snoozes", hidden)!.GetValue(vm)!;
            deadlines[later.ThreadId] = now.AddMinutes(-1);
            typeof(MainWindowViewModel).GetMethod("ExpireThreadSnoozes", hidden)!.Invoke(vm, null);
            Pump(250);
            Require(!toggle.IsEffectivelyVisible && Ids().Order().SequenceEqual(["active", "later", "settled", "sooner"]) &&
                vm.ActiveThread?.ThreadId == sooner.ThreadId && store.ListThreads().All(t => t.Turns.Count == 0),
                "expiry removes the empty header and returns the last row exactly once without sending or navigating");

            // Even with all three shelves populated, the recent list must keep a clickable row.
            sidebar.Height = 520;
            vm.Threads.Move(vm.Threads.IndexOf(active), 0);
            for (var i = 0; i < 12; i++)
            {
                vm.Threads.Add(active with { ThreadId = $"running-{i}", Status = ThreadStatus.Running });
                vm.Threads.Add(settled with { ThreadId = $"done-{i}" });
            }
            vm.Snooze(later, now.AddDays(1));
            vm.Snooze(sooner, now.AddDays(2));
            Pump(260);
            Click(window, toggle, 260);
            var recent = sidebar.FindControl<ScrollViewer>("RecentThreadScroll")!;
            var running = sidebar.FindControl<ItemsControl>("RunningShelfRows")!.FindAncestorOfType<ScrollViewer>()!;
            var done = sidebar.FindControl<ItemsControl>("SettledShelfRows")!.FindAncestorOfType<ScrollViewer>()!;
            bool Reachable()
            {
                var card = Rows().Single(row => Id(row) == "active");
                return recent.Bounds.Height >= card.Bounds.Height && card.Bounds.Height > 0 &&
                    window.InputHitTest(Center(card, window)) is Visual hit && (hit == card || card.IsVisualAncestorOf(hit));
            }
            Require(toggle.IsChecked == true && vm.CanShowMoreRunning && vm.CanShowMoreSettled &&
                sidebar.Bounds.Height == 520 && Reachable(),
                "a short native sidebar keeps an active conversation reachable above three populated shelves");
            vm.Snooze(later, null);
            vm.Snooze(sooner, null);
            Pump(260);
            Require(!toggle.IsEffectivelyVisible && running.Bounds.Height >= 78 && done.Bounds.Height >= 37 && Reachable(),
                "after the last wake a dense working and settled shelf cannot starve the active list");
            sidebar.Height = 790;
            Pump(260);
            Require(running.Bounds.Height == 155 && done.Bounds.Height == 198 && Reachable(),
                "tall windows without snoozes restore the normal working and settled viewport sizes");

            Button[] Rows() => sidebar.GetVisualDescendants().OfType<Button>()
                .Where(b => b.IsEffectivelyVisible && b.Classes.Contains("threadRow") && b.DataContext is ThreadRow)
                .OrderBy(b => Center(b, window).Y).ToArray();
            static string Id(Button b) => ((ThreadRow)b.DataContext!).Thread.ThreadId;
            string[] Ids() => Rows().Select(Id).ToArray();
            void Press(Key key)
            {
                window.KeyPress(key, RawInputModifiers.None, default, null);
                window.KeyRelease(key, RawInputModifiers.None, default, null);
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
