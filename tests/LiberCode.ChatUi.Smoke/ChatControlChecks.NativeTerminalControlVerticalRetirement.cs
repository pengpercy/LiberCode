using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using LiberCode.Controls;
using LiberCode.Core.Terminal;
using LiberCode.ViewModels;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Frozen terminalInput.test.ts:10 Ctrl+Up, exact local inert native
    // gesture plus synchronous viewport ownership loss; no new recognition.
    internal static void NativeTerminalControlVerticalRetirement()
    {
        Require(OperatingSystem.IsLinux(), "Linux local native terminal routing only");
        CheckNativeDraftMetaLetter(controlVertical: true);
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        using var first = new TerminalTab("same-id", "First local inert terminal", "");
        using var second = new TerminalTab("same-id", "Second local inert terminal", "");
        using var sinkA = new MetaLetterFrameSink();
        using var sinkB = new MetaLetterFrameSink();
        using var sessionA = Attach(first, sinkA);
        using var sessionB = Attach(second, sinkB);
        var a = new TerminalCanvas { Session = first };
        var b = new TerminalCanvas { Session = second };
        var panes = new Grid { RowDefinitions = new RowDefinitions("*,*"), Children = { a, b } };
        Grid.SetRow(b, 1);
        var window = new Window { Width = 700, Height = 560, Content = panes };
        window.Show(); window.Activate();
        var expectedA = "";
        var expectedB = "";
        var countA = 0;
        var countB = 0;
        const string up = "\u001b[1;5A", down = "\u001b[1;5B";
        try
        {
            Pump(180);
            Focus(a);
            Require(Owns(a) && sinkA.FrameCount == 0 && sinkB.FrameCount == 0 &&
                ReferenceEquals(a.Session, first) && ReferenceEquals(b.Session, second) &&
                first.Id == second.Id && !ReferenceEquals(first, second), "actual exact same-ID independent inert endpoints are silent");
            Press(a, Key.Down, PhysicalKey.ArrowDown, RawInputModifiers.None);
            AddA("\u001b[B");
            Press(a, Key.Up, PhysicalKey.ArrowUp, RawInputModifiers.Control); AddA(up);
            Press(a, Key.Down, PhysicalKey.ArrowDown, RawInputModifiers.Control); AddA(down);
            first.ScreenBuffer.FeedText("\u001b[?1h");
            Require(first.ScreenBuffer.ApplicationCursorKeys && !second.ScreenBuffer.ApplicationCursorKeys,
                "only the original independent native screen entered application cursor mode");
            Press(a, Key.Up, PhysicalKey.ArrowUp, RawInputModifiers.None); AddA("\u001bOA");
            Press(a, Key.Up, PhysicalKey.ArrowUp, RawInputModifiers.Control); AddA(up);
            Press(a, Key.Down, PhysicalKey.ArrowDown, RawInputModifiers.Control); AddA(down);
            Console.WriteLine("Native Ctrl vertical preflight: actual focused Ctrl+Up/Down exact CSI, independent same-ID endpoint, ordinary and DECCKM cursor modes preserved.");

            RetireOnReset(restore: false, key: Key.Up);
            Press(a, Key.Down, PhysicalKey.ArrowDown, RawInputModifiers.Control); AddB(down);
            a.Session = first; Pump(70);
            Require(Owns(a) && ReferenceEquals(a.Session, first), "actual new original attachment is focused");
            Press(a, Key.Up, PhysicalKey.ArrowUp, RawInputModifiers.Control); AddA(up);
            RetireOnReset(restore: true, key: Key.Down);
            Press(a, Key.Down, PhysicalKey.ArrowDown, RawInputModifiers.Control); AddA(down);
            first.ScreenBuffer.FeedText("\u001b[?1l");
            Press(a, Key.Up, PhysicalKey.ArrowUp, RawInputModifiers.None); AddA("\u001b[A");
            Focus(b);
            Press(b, Key.Up, PhysicalKey.ArrowUp, RawInputModifiers.Control); AddB(up);
            Require(Owns(b) && !a.IsFocused && Exact(), "fresh physical peer focus sends only its exact independent Ctrl frame");
            Console.WriteLine("Native Ctrl vertical retirement accepted: actual same-ID replacement and attachment ABA consume old vertical Ctrl key without terminal bytes; fresh exact owners and application modes remain valid.");
        }
        finally { window.Close(); }

        bool Owns(TerminalCanvas canvas) => window.IsActive && canvas.IsEffectivelyVisible &&
            canvas.IsAttachedToVisualTree() && canvas.IsFocused && ReferenceEquals(window.FocusManager?.GetFocusedElement(), canvas);
        bool Exact() => sinkA.Text == expectedA && sinkB.Text == expectedB && sinkA.FrameCount == countA && sinkB.FrameCount == countB;
        void AddA(string value)
        {
            expectedA += value; countA++;
            WaitFor(Exact, "original terminal got exactly its expected new single frame and no peer bytes");
        }
        void AddB(string value)
        {
            expectedB += value; countB++;
            WaitFor(Exact, "peer terminal got exactly its expected new single frame and no original bytes");
        }
        void Focus(TerminalCanvas canvas)
        {
            var point = canvas.TranslatePoint(new Point(30, 30), window)!.Value;
            Require(window.InputHitTest(point) is Visual hit && (ReferenceEquals(hit, canvas) || canvas.IsVisualAncestorOf(hit)),
                "actual pointer belongs to this mounted terminal");
            window.MouseMove(point); window.MouseDown(point, MouseButton.Left); window.MouseUp(point, MouseButton.Left);
            Pump(80);
            Require(Owns(canvas), "actual pointer focuses only its requested canvas");
        }
        void Press(TerminalCanvas canvas, Key key, PhysicalKey physical, RawInputModifiers mods)
        {
            Require(Owns(canvas), "physical vertical key has exact mounted focus before input");
            var observed = 0;
            var handled = false;
            void Observe(object? _, KeyEventArgs args)
            {
                if (!ReferenceEquals(args.Source, canvas) || args.Key != key) return;
                observed++;
                handled = args.Handled;
            }
            window.AddHandler(InputElement.KeyDownEvent, Observe, RoutingStrategies.Bubble, handledEventsToo: true);
            try
            {
                window.KeyPress(key, mods, physical, null);
                window.KeyRelease(key, mods, physical, null);
                Pump(100);
                Require(observed == 1 && handled, "actual vertical raw key follows its normal routed consumed path, no synthesized product call");
            }
            finally { window.RemoveHandler(InputElement.KeyDownEvent, Observe); }
        }
        void RetireOnReset(bool restore, Key key)
        {
            var rows = first.ScreenBuffer.GetSnapshot(0).Rows;
            first.ScreenBuffer.FeedText("\u001b[H" + string.Join("\r\n",
                Enumerable.Range(0, rows + 12).Select(index => $"control-vertical-history-{index:D3}")));
            Pump(75);
            var offset = typeof(TerminalCanvas).GetField("_scrollOffset", hidden)!;
            var visitField = typeof(TerminalCanvas).GetField("_terminalAttachmentVisit", hidden)!;
            var point = a.TranslatePoint(new Point(30, 30), window)!.Value;
            Require(Owns(a) && ReferenceEquals(a.Session, first) && first.ScreenBuffer.ScrollbackCount >= 12 &&
                window.InputHitTest(point) is Visual hit && (ReferenceEquals(hit, a) || a.IsVisualAncestorOf(hit)),
                "actual original mounted terminal has real scrollback and owns wheel hit");
            window.MouseMove(point); window.MouseWheel(point, new Vector(0, 1), default); Pump(70);
            Require((int)offset.GetValue(a)! > 0 && Owns(a), "actual physical wheel leaves live position");
            var visit = (int)visitField.GetValue(a)!;
            var changed = typeof(TerminalCanvas).GetEvent("ScrollbackViewportChanged", hidden)!;
            var add = changed.GetAddMethod(true)!; var remove = changed.GetRemoveMethod(true)!;
            var callback = 0;
            EventHandler onReset = (_, _) =>
            {
                if (callback != 0 || (int)offset.GetValue(a)! != 0 || !ReferenceEquals(a.Session, first)) return;
                callback++;
                a.Session = second;
                Require(ReferenceEquals(a.Session, second) && first.Id == second.Id && (int)visitField.GetValue(a)! > visit,
                    "actual synchronous viewport reset replaced exact original attachment with independent same-ID tab");
                if (restore) a.Session = first;
            };
            add.Invoke(a, [onReset]);
            try
            {
                Press(a, key, key == Key.Up ? PhysicalKey.ArrowUp : PhysicalKey.ArrowDown, RawInputModifiers.Control);
                Require(callback == 1 && (int)offset.GetValue(a)! == 0 &&
                    (int)visitField.GetValue(a)! > visit && Owns(a) && ReferenceEquals(a.Session, restore ? first : second),
                    "actual consumed vertical key crossed exact requested synchronous attachment reset");
                if (!restore && sinkA.Text == expectedA && sinkA.FrameCount == countA &&
                    sinkB.Text == expectedB + up && sinkB.FrameCount == countB + 1)
                    Console.WriteLine("Native Ctrl vertical OLD red: old physical Ctrl+Up CSI entered the independent same-ID replacement after actual scrollback reset.");
                Require(Exact(), "retired vertical Ctrl input never enters either original or replacement endpoint");
            }
            finally { remove.Invoke(a, [onReset]); }
        }
        static InteractivePtySession Attach(TerminalTab tab, MetaLetterFrameSink sink)
        {
            // Exact already accepted in-memory transport; no process spawn.
            var plan = ControlledSshPtyPlan.Prepare(Environment.ProcessPath!, AppContext.BaseDirectory,
                "offline-fixture", "/fixture", registered: true)!;
            var ctor = typeof(InteractivePtySession).GetConstructor(hidden, null,
                [typeof(string), typeof(ControlledSshPtyPlan), typeof(ITerminalPtyTransport), typeof(byte[]), typeof(VtScreenBuffer)], null)!;
            var session = (InteractivePtySession)ctor.Invoke([tab.Id, plan, sink, Array.Empty<byte>(), tab.ScreenBuffer]);
            typeof(TerminalTab).GetField("_ptySession", hidden)!.SetValue(tab, Task.FromResult(session));
            return session;
        }
    }
}
