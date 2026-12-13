using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Sidebar.shiftGuard.browser.test.ts:74. Unpin moves A off the top on
    // release. The pointer stays put; the next real click belongs to B.
    internal static void NativeSidebarOwnShift()
    {
        foreach (var (hold, cancel) in new[] { (0, false), (501, true), (501, false) })
        {
            var seed = new InMemoryOrchestrationEngine();
            var entries = new[] { "Alpha", "Bravo", "Charlie" }.Select(name =>
                seed.CreateThread("own-shift", "Fixture", name, Selection)).ToArray();
            var vm = new MainWindowViewModel(new InMemoryOrchestrationEngine(entries), staticPreview: true);
            var order = vm.RecentThreads.Select(row => row.Thread).ToArray();
            Require(order.Length == 3 && order.All(t => !t.IsPinned), "three ordinary conversation rows");
            var (a, b, c) = (order[2], order[0], order[1]);
            vm.ActiveThread = c;
            vm.SetPinned(a, true);
            var sidebar = new WorkspaceSidebar { DataContext = vm };
            var clock = new SidebarShiftTestClock();
            typeof(WorkspaceSidebar).GetField("_sidebarShiftClock", BindingFlags.Instance | BindingFlags.NonPublic)!
                .SetValue(sidebar, clock);
            var window = new Window { Width = 440, Height = 740, Content = sidebar };
            window.Show();
            try
            {
                Pump(200);
                var unpin = sidebar.GetVisualDescendants().OfType<Button>().Single(button =>
                    button.IsEffectivelyVisible && button.Classes.Contains("unpinAction") &&
                    button.DataContext is ThreadRow row && row.Thread.ThreadId == a.ThreadId);
                IPointer? pointer = null;
                var clicks = 0;
                unpin.AddHandler(InputElement.PointerPressedEvent, (_, press) => pointer = press.Pointer,
                    RoutingStrategies.Tunnel, handledEventsToo: true);
                unpin.AddHandler(Button.ClickEvent, (_, _) => clicks++, handledEventsToo: true);
                var point = Center(unpin, window);
                window.MouseMove(point);
                Pump(80);
                Require(ReferenceEquals(Hit(), unpin) && vm.RecentThreads[0].Thread.ThreadId == a.ThreadId,
                    "the native unpin button on A owns this point");
                window.MouseDown(point, MouseButton.Left);
                clock.Advance(TimeSpan.FromMilliseconds(hold));
                Require(unpin.IsPressed && vm.RecentThreads[0].Thread.IsPinned && pointer is not null,
                    "the press alone does not reorder the sidebar");
                if (cancel)
                {
                    // A real capture transfer keeps the mouse at the original
                    // point, but the action no longer owns this release.
                    var held = pointer!;
                    held.Capture(sidebar);
                    Require(ReferenceEquals(held.Captured, sidebar) && !unpin.IsPressed,
                        "the unpin button lost the held pointer");
                }
                window.MouseUp(point, MouseButton.Left);
                Pump(140);
                if (cancel)
                {
                    Require(clicks == 0 && vm.RecentThreads[0].Thread.IsPinned && ReferenceEquals(Hit(), unpin),
                        "a canceled release at the same position did not invoke Unpin");
                    window.MouseMove(point);
                    Pump(60);
                    vm.SetPinned(a, false); // independent background update, not a click
                    Pump(140);
                    Require(HitsRow(b.ThreadId) && vm.ActiveThread?.ThreadId == c.ThreadId,
                        "background unpin put B at the same point after the canceled gesture");
                    Tap();
                    clock.Advance(TimeSpan.FromMilliseconds(499));
                    Tap();
                    Require(vm.ActiveThread?.ThreadId == c.ThreadId, "capture loss must not bless a passive shift");
                    clock.Advance(TimeSpan.FromMilliseconds(1));
                    Tap();
                    Require(vm.ActiveThread?.ThreadId == b.ThreadId, "the passive guard expires even after capture loss");
                    continue;
                }
                Require(clicks == 1 && vm.RecentThreads.All(row => !row.Thread.IsPinned) &&
                    vm.ActiveThread?.ThreadId == c.ThreadId && HitsRow(b.ThreadId),
                    "unpinning A once moved B under the stationary pointer without opening a thread");
                Tap();
                Require(vm.ActiveThread?.ThreadId == b.ThreadId,
                    $"the click immediately following a {hold} ms unpin must open B, not be swallowed as a passive shift");

                // Selecting B can rebuild the row and end the prior hover. Start
                // the independent passive check with a real move inside B, then
                // keep that new aim stationary across the background settlement.
                Require(HitsRow(b.ThreadId), "the selected B row is under the original pointer");
                var previous = point;
                point = Center(Hit()!, window);
                Require(Math.Abs(previous.X - point.X) + Math.Abs(previous.Y - point.Y) > 3,
                    "the passive comparison starts at a distinct point inside B");
                window.MouseMove(point);
                Pump(60);
                const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
                Require(HitsRow(b.ThreadId) &&
                    typeof(WorkspaceSidebar).GetField("_sidebarPointerAim", hidden)!.GetValue(sidebar) is Point aim &&
                    window.TranslatePoint(point, sidebar) is Point target &&
                    Math.Abs(aim.X - target.X) + Math.Abs(aim.Y - target.Y) <= 3 &&
                    (string?)typeof(WorkspaceSidebar).GetField("_sidebarAimRow", hidden)!.GetValue(sidebar) == b.ThreadId,
                    "the native guard tracks the new B aim before a passive change");
                clock.Advance(TimeSpan.FromMilliseconds(500));
                vm.SetSettled(b, true);
                Pump(140);
                Require(HitsRow(c.ThreadId) && vm.ActiveThread?.ThreadId == b.ThreadId,
                    "background settlement moved C under the stationary pointer without selecting it");
                Tap();
                clock.Advance(TimeSpan.FromMilliseconds(499));
                Tap();
                Require(vm.ActiveThread?.ThreadId == b.ThreadId, "neither the dropped press nor its release unlocks C");
                clock.Advance(TimeSpan.FromMilliseconds(1));
                Tap();
                Require(vm.ActiveThread?.ThreadId == c.ThreadId && vm.Threads.Count == 3 &&
                    vm.Threads.All(thread => thread.Turns.Count == 0), "C opens at the exact passive boundary without sending");

                Button? Hit() => (window.InputHitTest(point) as Visual)?.FindAncestorOfType<Button>(includeSelf: true);
                bool HitsRow(string id) => Hit() is { DataContext: ThreadRow row } button &&
                    button.Classes.Contains("threadRow") && row.Thread.ThreadId == id;
                void Tap()
                {
                    window.MouseDown(point, MouseButton.Left);
                    window.MouseUp(point, MouseButton.Left);
                    Pump(140);
                }
            }
            finally { window.Close(); }
        }
        Console.WriteLine("Native sidebar: immediate successor after short and held unpin; capture loss and passive 499/500 ms preserved.");
    }
}
