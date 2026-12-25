using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using LiberCode.Controls;
using LiberCode.Core.Terminal;
using LiberCode.ViewModels;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Linux local xterm-256color plain F1-F12 only, actual native focus and
    // inert byte endpoints. No physical PTY, shell, SSH, or provider starts.
    internal static void NativeTerminalFunctionKeys()
    {
        Require(OperatingSystem.IsLinux(), "Linux native terminal keyboard routing only");
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        (Key Key, PhysicalKey Physical, string Frame)[] functions =
        [
            (Key.F1, PhysicalKey.F1, "\u001bOP"), (Key.F2, PhysicalKey.F2, "\u001bOQ"),
            (Key.F3, PhysicalKey.F3, "\u001bOR"), (Key.F4, PhysicalKey.F4, "\u001bOS"),
            (Key.F5, PhysicalKey.F5, "\u001b[15~"), (Key.F6, PhysicalKey.F6, "\u001b[17~"),
            (Key.F7, PhysicalKey.F7, "\u001b[18~"), (Key.F8, PhysicalKey.F8, "\u001b[19~"),
            (Key.F9, PhysicalKey.F9, "\u001b[20~"), (Key.F10, PhysicalKey.F10, "\u001b[21~"),
            (Key.F11, PhysicalKey.F11, "\u001b[23~"), (Key.F12, PhysicalKey.F12, "\u001b[24~")
        ];
        using var first = new TerminalTab("function-keys-first", "Fixture A", "");
        using var second = new TerminalTab("function-keys-second", "Fixture B", "");
        using var sinkA = new FaultingFrameSink();
        using var sinkB = new FaultingFrameSink();
        using var sessionA = Attach(first, sinkA);
        using var sessionB = Attach(second, sinkB);
        var a = new TerminalCanvas { Session = first };
        var b = new TerminalCanvas { Session = second };
        var outside = new Button { Content = "Ordinary nonterminal control", HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left };
        var panes = new Grid { RowDefinitions = new RowDefinitions("*,*,Auto"), Children = { a, b, outside } };
        Grid.SetRow(b, 1); Grid.SetRow(outside, 2);
        var window = new Window { Width = 700, Height = 590, Content = panes };
        window.Show(); window.Activate();
        try
        {
            Pump(180);
            FocusByPointer(a);
            Require(window.IsActive && Owns(a) && !b.IsFocused && Inert(first) && Inert(second) &&
                ReferenceEquals(a.Session, first) && ReferenceEquals(b.Session, second) &&
                sinkA.Text.Length == 0 && sinkB.Text.Length == 0,
                "actual local native terminal focus and inert endpoint ownership");
            Press(Key.Tab, PhysicalKey.Tab);
            Press(Key.Up, PhysicalKey.ArrowUp);
            const string preflight = "\t\u001b[A";
            WaitFor(() => sinkA.Text.Length >= preflight.Length, "actual ordinary keys reach first endpoint");
            Require(sinkA.Text == preflight && sinkB.Text.Length == 0 && Owns(a) && Inert(first) && Inert(second),
                "ordinary Tab and Up prove exact existing route and silent peer");
            Console.WriteLine("native terminal function keys preflight: actual owned local canvas and ordinary Tab/Up exact inert endpoint bytes, peer silent");

            // Four representative physical keys from SS3 and CSI ranges;
            // intended old red only if ALL of them produce no bytes at all.
            int[] initial = [0, 1, 4, 9];
            foreach (var i in initial)
            {
                Press(functions[i].Key, functions[i].Physical);
                Require(Owns(a) && !b.IsFocused && sinkB.Text.Length == 0 && Inert(first) && Inert(second),
                    "each actual plain function key retains first native pane ownership");
            }
            Pump(120);
            if (sinkA.Text == preflight)
                throw new InvalidOperationException("native terminal function keys red: actual focused F1 F2 F5 F10 produce no local terminal frames");
            var expectedA = preflight + string.Concat(initial.Select(i => functions[i].Frame));
            Require(sinkA.Text == expectedA,
                "F1 F2 F5 F10 emit exactly their xterm frames with no duplicate or ordinary key");
            foreach (var i in Enumerable.Range(0, functions.Length).Except(initial))
            {
                var function = functions[i];
                Press(function.Key, function.Physical);
                expectedA += function.Frame;
                WaitFor(() => sinkA.Text.Length >= expectedA.Length, "remaining plain function key reaches local endpoint");
                Require(sinkA.Text == expectedA && sinkB.Text.Length == 0 && Owns(a),
                    $"exact one local frame for {function.Key}");
            }

            // Modified function keys retain their previous behavior (no
            // fabricated plain sequence). This deliberately does not add
            // xterm modifier encoding or any workspace shortcut handling.
            Press(Key.F1, PhysicalKey.F1, RawInputModifiers.Shift);
            Press(Key.F2, PhysicalKey.F2, RawInputModifiers.Control);
            Press(Key.F10, PhysicalKey.F10, RawInputModifiers.Alt);
            Press(Key.F5, PhysicalKey.F5, RawInputModifiers.Control | RawInputModifiers.Shift);
            Pump(100);
            Require(sinkA.Text == expectedA && sinkB.Text.Length == 0 && Owns(a),
                "modified function keys do not enter the new plain key path");

            first.ScreenBuffer.FeedText("primary witness");
            Pump(70);
            Require(Row(first, "primary witness"), "actual primary screen contains original witness");
            first.ScreenBuffer.FeedText("\u001b[?1049h\u001b[?1halt screen witness");
            Pump(80);
            Require(Row(first, "alt screen witness") && first.ScreenBuffer.ApplicationCursorKeys,
                "actual alternate screen and application-cursor mode are active");
            foreach (var function in functions)
            {
                Press(function.Key, function.Physical);
                expectedA += function.Frame;
                WaitFor(() => sinkA.Text.Length >= expectedA.Length, "alternate-mode function key reaches local endpoint");
                Require(sinkA.Text == expectedA && sinkB.Text.Length == 0 && Owns(a),
                    $"alternate-mode exact one local frame for {function.Key}");
            }
            first.ScreenBuffer.FeedText("\u001b[?1049l\u001b[?1l");
            Pump(80);
            Require(Row(first, "primary witness") && !first.ScreenBuffer.ApplicationCursorKeys,
                "primary screen and normal cursor mode restore unchanged");

            FocusByPointer(b);
            Press(Key.Tab, PhysicalKey.Tab);
            Press(Key.F6, PhysicalKey.F6);
            Press(Key.F12, PhysicalKey.F12);
            var expectedB = "\t" + functions[5].Frame + functions[11].Frame;
            WaitFor(() => sinkB.Text.Length >= expectedB.Length, "new peer owns actual plain keys");
            Require(Owns(b) && !a.IsFocused && sinkB.Text == expectedB && sinkA.Text == expectedA,
                "actual peer focus routes only its exact frames, prior pane unchanged");
            FocusByPointer(outside);
            Press(Key.F2, PhysicalKey.F2);
            Press(Key.F6, PhysicalKey.F6);
            Require(Owns(outside) && !a.IsFocused && !b.IsFocused &&
                sinkA.Text == expectedA && sinkB.Text == expectedB && Inert(first) && Inert(second),
                "physical nonterminal focus does not acquire either terminal endpoint");
            Console.WriteLine("native terminal function keys accepted: exact plain Linux F1-F12 local frames, modified keys unchanged, actual VT modes, peer and nonterminal focus ownership, inert bytes only");
        }
        finally { window.Close(); }

        static bool Row(TerminalTab tab, string text) =>
            new string(tab.ScreenBuffer.GetSnapshot(0).Lines[0].Take(text.Length).Select(cell => cell.Char).ToArray()) == text;
        static bool Inert(TerminalTab tab) => tab.RemoteHost is null && tab.WorkingDirectory is null &&
            typeof(TerminalTab).GetField("_session", hidden)!.GetValue(tab) is null;
        static InteractivePtySession Attach(TerminalTab tab, FaultingFrameSink sink)
        {
            var plan = ControlledSshPtyPlan.Prepare(Environment.ProcessPath!, AppContext.BaseDirectory,
                "offline-fixture", "/fixture", registered: true)!;
            var ctor = typeof(InteractivePtySession).GetConstructor(hidden, null,
                [typeof(string), typeof(ControlledSshPtyPlan), typeof(ITerminalPtyTransport), typeof(byte[]), typeof(VtScreenBuffer)], null)!;
            var session = (InteractivePtySession)ctor.Invoke([tab.Id, plan, sink, Array.Empty<byte>(), tab.ScreenBuffer]);
            typeof(TerminalTab).GetField("_ptySession", hidden)!.SetValue(tab, Task.FromResult(session));
            return session;
        }
        bool Owns(Control control) => control.IsFocused && ReferenceEquals(window.FocusManager?.GetFocusedElement(), control);
        void FocusByPointer(Control control)
        {
            var at = control.TranslatePoint(new Point(Math.Min(30, control.Bounds.Width / 2),
                Math.Min(30, control.Bounds.Height / 2)), window)!.Value;
            Require(window.InputHitTest(at) is Visual hit && (ReferenceEquals(hit, control) || control.IsVisualAncestorOf(hit)),
                "physical pointer target belongs to the requested actual control");
            window.MouseMove(at); window.MouseDown(at, MouseButton.Left); window.MouseUp(at, MouseButton.Left); Pump(80);
            Require(Owns(control), "actual physical target receives focus");
        }
        void Press(Key key, PhysicalKey physical, RawInputModifiers modifiers = RawInputModifiers.None)
        {
            window.KeyPress(key, modifiers, physical, null);
            window.KeyRelease(key, modifiers, physical, null);
            Pump(65);
        }
    }
}
