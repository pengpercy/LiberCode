using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using LiberCode.Core.Orchestration;
using LiberCode.ViewModels;
using LiberCode.Views;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeSidebarPassiveShift()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        var seed = new InMemoryOrchestrationEngine();
        var entries = new[] { "Alpha", "Bravo", "Charlie", "Delta" }.Select(name =>
            seed.CreateThread("shift-fixture", "Fixture", name, Selection)).ToArray();
        var vm = new MainWindowViewModel(new InMemoryOrchestrationEngine(entries), staticPreview: true);
        var sidebar = new WorkspaceSidebar { DataContext = vm };
        var clock = new SidebarShiftTestClock();
        // Old product lacks this seam and still runs the actual interaction.
        typeof(WorkspaceSidebar).GetField("_sidebarShiftClock", hidden)?.SetValue(sidebar, clock);
        var window = new Window { Width = 440, Height = 740, Content = sidebar };
        window.Show();
        try
        {
            Pump(200);
            var rows = Rows();
            Require(rows.Length == 4, "four actual native conversation rows are mounted");
            var active = ((ThreadRow)rows[3].DataContext!).Thread;
            vm.ActiveThread = active;
            Pump(120);
            rows = Rows();
            var first = ((ThreadRow)rows[0].DataContext!).Thread;
            var next = ((ThreadRow)rows[1].DataContext!).Thread;
            var untouched = ((ThreadRow)rows[2].DataContext!).Thread;
            var pointer = Center(rows[0], window);
            window.MouseMove(pointer);
            Pump(50);
            vm.Threads.Remove(first);
            typeof(MainWindowViewModel).GetMethod("UpdateThreadRows", hidden)!.Invoke(vm, [false]);
            Pump(140);
            var shifted = Rows().Single(button => ((ThreadRow)button.DataContext!).Thread.ThreadId == next.ThreadId);
            Require(Math.Abs(Center(shifted, window).Y - pointer.Y) < 2 && vm.ActiveThread?.ThreadId == active.ThreadId,
                "an actual passive layout shift places a different conversation under the stationary pointer");
            clock.Advance(TimeSpan.FromMilliseconds(499));
            Tap(pointer);
            Require(vm.ActiveThread?.ThreadId == active.ThreadId,
                "the native sidebar ignores a stationary press handed to a passively shifted row before 500 ms");
            clock.Advance(TimeSpan.FromMilliseconds(1));
            Tap(pointer);
            Require(vm.ActiveThread?.ThreadId == next.ThreadId,
                "the same physical native press succeeds when the monotonic 500 ms expires");

            var keyboard = Rows().Single(button => ((ThreadRow)button.DataContext!).Thread.ThreadId == untouched.ThreadId);
            Require(keyboard.Focus(), "the native conversation button can take keyboard focus");
            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            window.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            Pump(140);
            Require(vm.ActiveThread?.ThreadId == untouched.ThreadId, "native keyboard navigation is not intercepted by pointer protection");
            Console.WriteLine("Native sidebar stationary pointer: passive shift redirection blocked for an exact 500ms, local navigation still works.");
        }
        finally { window.Close(); }

        Button[] Rows() => sidebar.GetVisualDescendants().OfType<Button>()
            .Where(button => button.IsEffectivelyVisible && button.Classes.Contains("threadRow") && button.DataContext is ThreadRow)
            .OrderBy(button => Center(button, window).Y).ToArray();

        void Tap(Point point)
        {
            window.MouseDown(point, MouseButton.Left);
            window.MouseUp(point, MouseButton.Left);
            Pump(140);
        }
    }

    // Frozen Sidebar.shiftGuard.browser.test.ts:61: an actual small layout
    // nudge must not turn a valid click into a 500-ms dropped press.
    internal static void NativeSidebarSmallShift()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        var seed = new InMemoryOrchestrationEngine();
        var entries = new[] { "Alpha", "Bravo", "Charlie", "Delta" }.Select(name =>
            seed.CreateThread("small-shift-fixture", "Fixture", name, Selection)).ToArray();
        var vm = new MainWindowViewModel(new InMemoryOrchestrationEngine(entries), staticPreview: true);
        var sidebar = new WorkspaceSidebar { DataContext = vm };
        var clock = new SidebarShiftTestClock();
        typeof(WorkspaceSidebar).GetField("_sidebarShiftClock", hidden)!.SetValue(sidebar, clock);
        var window = new Window { Width = 440, Height = 740, Content = sidebar };
        window.Show();
        try
        {
            Pump(200);
            var scroll = sidebar.FindControl<ScrollViewer>("RecentThreadScroll")!;
            var list = (StackPanel)scroll.Content!;
            list.Margin = new Thickness(0, 12, 0, 0);
            Pump(140);
            var rows = Rows();
            Require(rows.Length == 4, "four real native conversation rows are mounted");
            var active = ((ThreadRow)rows[2].DataContext!).Thread;
            vm.ActiveThread = active;
            Pump(120);
            rows = Rows();
            var first = rows[0];
            var second = rows[1];
            var next = ((ThreadRow)second.DataContext!).Thread;
            var before = Top(second);
            var pointer = first.TranslatePoint(new Point(first.Bounds.Width / 2, first.Bounds.Height - 2), window)!.Value;
            window.MouseMove(pointer);
            Pump(70);
            Require(Hits(first) && (string?)typeof(WorkspaceSidebar).GetField("_sidebarAimRow", hidden)!.GetValue(sidebar) ==
                ((ThreadRow)first.DataContext!).Thread.ThreadId, "the stationary real pointer initially aims at A");
            // Same actual list, layout-only change. Eight DIP crosses the four-DIP
            // inter-row gap but is far less than half the mounted row height.
            list.Margin = new Thickness(0, 4, 0, 0);
            Pump(140);
            var shifted = Rows().Single(button => ((ThreadRow)button.DataContext!).Thread.ThreadId == next.ThreadId);
            var delta = before - Top(shifted);
            Require(delta > 0 && delta * 2 < shifted.Bounds.Height && Hits(shifted) &&
                vm.ActiveThread?.ThreadId == active.ThreadId &&
                typeof(WorkspaceSidebar).GetField("_sidebarPointerAim", hidden)!.GetValue(sidebar) is Point aim &&
                window.TranslatePoint(pointer, sidebar) is Point target &&
                Math.Abs(aim.X - target.X) + Math.Abs(aim.Y - target.Y) <= 3,
                $"stationary real hit hands off to B after a small own-row displacement ({delta}, row {shifted.Bounds.Height})");
            Console.WriteLine("native sidebar small shift preflight: actual stationary A-to-B hit, B displaced under half its mounted height");
            window.MouseDown(pointer, MouseButton.Left);
            window.MouseUp(pointer, MouseButton.Left);
            Pump(140);
            if (vm.ActiveThread?.ThreadId == active.ThreadId)
                Console.WriteLine("native sidebar small shift old outcome: small passive nudge dropped the actual B click");
            Require(vm.ActiveThread?.ThreadId == next.ThreadId && vm.Threads.Count == 4 &&
                vm.Threads.All(thread => thread.Turns.Count == 0),
                "native sidebar small shift red: physical B click is accepted immediately after a sub-half-row passive nudge");
            Console.WriteLine("Native sidebar small passive nudge: immediate B navigation without waiting 500ms.");
            bool Hits(Button button) => window.InputHitTest(pointer) is Visual hit &&
                (ReferenceEquals(button, hit) || button.IsVisualAncestorOf(hit));
        }
        finally { window.Close(); }

        Button[] Rows() => sidebar.GetVisualDescendants().OfType<Button>()
            .Where(button => button.IsEffectivelyVisible && button.Classes.Contains("threadRow") && button.DataContext is ThreadRow)
            .OrderBy(Top).ToArray();
        double Top(Button button) => button.TranslatePoint(new Point(0, 0), window)!.Value.Y;
    }

    private sealed class SidebarShiftTestClock : TimeProvider
    {
        private long _ticks;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => _ticks;
        internal void Advance(TimeSpan delta) => _ticks += delta.Ticks;
    }
}
