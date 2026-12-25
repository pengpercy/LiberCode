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
    // Exact local Linux plain Home/End DECCKM mode. Native focus and inert
    // frame endpoints only; no physical PTY, shell, SSH or network starts.
    internal static void NativeTerminalHomeEnd()
    {
        Require(OperatingSystem.IsLinux(), "Linux native local terminal keyboard only");
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string csi = "\u001b[H\u001b[F", ss3 = "\u001bOH\u001bOF";
        using var first = new TerminalTab("home-end-first", "Fixture A", "");
        using var second = new TerminalTab("home-end-second", "Fixture B", "");
        using var sinkA = new FaultingFrameSink();
        using var sinkB = new FaultingFrameSink();
        using var sessionA = Attach(first, sinkA);
        using var sessionB = Attach(second, sinkB);
        var a = new TerminalCanvas { Session = first };
        var b = new TerminalCanvas { Session = second };
        var panes = new Grid { RowDefinitions = new RowDefinitions("*,*"), Children = { a, b } };
        Grid.SetRow(b, 1);
        var window = new Window { Width = 700, Height = 560, Content = panes };
        window.Show(); window.Activate();
        try
        {
            Pump(180);
            FocusByPointer(a);
            Require(window.IsActive && Owns(a) && !b.IsFocused && Inert(first) && Inert(second) &&
                ReferenceEquals(a.Session, first) && ReferenceEquals(b.Session, second) &&
                sinkA.Text.Length == 0 && sinkB.Text.Length == 0 &&
                !first.ScreenBuffer.ApplicationCursorKeys && !second.ScreenBuffer.ApplicationCursorKeys,
                "actual focused local canvas and ordinary cursor mode with silent peer");
            Press(Key.Home, PhysicalKey.Home);
            Press(Key.End, PhysicalKey.End);
            Press(Key.Up, PhysicalKey.ArrowUp);
            var expectedA = csi + "\u001b[A";
            WaitFor(() => sinkA.Text.Length >= expectedA.Length, "ordinary endpoint keys and arrow reach exact sink");
            Require(sinkA.Text == expectedA && sinkB.Text.Length == 0 && Owns(a),
                "normal Home/End and Up send their exact existing CSI");
            first.ScreenBuffer.FeedText("primary witness\u001b[?1h");
            Pump(80);
            Require(Row(first, "primary witness") && first.ScreenBuffer.ApplicationCursorKeys &&
                !second.ScreenBuffer.ApplicationCursorKeys, "actual primary DECCKM enabled only for first terminal");
            Press(Key.Up, PhysicalKey.ArrowUp);
            expectedA += "\u001bOA";
            WaitFor(() => sinkA.Text.Length >= expectedA.Length, "existing application Up confirms DECCKM input");
            Require(sinkA.Text == expectedA && sinkB.Text.Length == 0 && Owns(a) && Inert(first) && Inert(second),
                "application Up already emits SS3 while actual endpoint ownership is retained");
            Console.WriteLine("native terminal Home/End preflight: actual owned local normal CSI endpoints and DECCKM SS3 Up, silent peer");
            Press(Key.Home, PhysicalKey.Home);
            Press(Key.End, PhysicalKey.End);
            WaitFor(() => sinkA.Text.Length >= expectedA.Length + csi.Length, "actual endpoint frames delivered");
            Require(Owns(a) && sinkB.Text.Length == 0 && first.ScreenBuffer.ApplicationCursorKeys &&
                !second.ScreenBuffer.ApplicationCursorKeys && Inert(first) && Inert(second),
                "actual primary DECCKM mode and exact endpoint ownership still hold");
            if (sinkA.Text == expectedA + csi)
                throw new InvalidOperationException("native terminal Home/End red: actual focused plain endpoints emit CSI in application cursor mode");
            expectedA += ss3;
            Require(sinkA.Text == expectedA, "plain Home/End emit exactly one SS3 each in application mode");

            // Exact modified endpoint inputs keep their previous CSI on the
            // primary screen without history. Existing paging regression
            // separately covers actual scrollback and its ownership.
            Require(first.ScreenBuffer.ScrollbackCount == 0, "primary fixture has no history to consume modified endpoints");
            Press(Key.Home, PhysicalKey.Home, RawInputModifiers.Control);
            Press(Key.End, PhysicalKey.End, RawInputModifiers.Shift | RawInputModifiers.Alt);
            Press(Key.Home, PhysicalKey.Home, RawInputModifiers.Control | RawInputModifiers.Shift);
            expectedA += csi + "\u001b[H";
            WaitFor(() => sinkA.Text.Length >= expectedA.Length, "modified endpoint keys keep their existing CSI");
            Require(sinkA.Text == expectedA && sinkB.Text.Length == 0 && Owns(a), "modified keys untouched in DECCKM");

            // Alternate screen does not itself select the key encoding:
            // enable/disable DECCKM within it, then restore the primary row.
            first.ScreenBuffer.FeedText("\u001b[?1049h\u001b[?1halt screen witness");
            Pump(80);
            Require(Row(first, "alt screen witness") && first.ScreenBuffer.ApplicationCursorKeys,
                "actual alternate screen/application mode");
            Press(Key.Home, PhysicalKey.Home);
            Press(Key.End, PhysicalKey.End);
            expectedA += ss3;
            WaitFor(() => sinkA.Text.Length >= expectedA.Length, "alternate application endpoints produce SS3");
            Require(sinkA.Text == expectedA && sinkB.Text.Length == 0 && Owns(a), "exact alternate application SS3");
            first.ScreenBuffer.FeedText("\u001b[?1l");
            Pump(80);
            Require(!first.ScreenBuffer.ApplicationCursorKeys && Row(first, "alt screen witness"),
                "actual alternate screen remains but application mode resets");
            Press(Key.Home, PhysicalKey.Home);
            Press(Key.End, PhysicalKey.End);
            expectedA += csi;
            WaitFor(() => sinkA.Text.Length >= expectedA.Length, "alternate ordinary endpoints produce CSI");
            Require(sinkA.Text == expectedA && sinkB.Text.Length == 0 && Owns(a), "exact alternate ordinary CSI");
            first.ScreenBuffer.FeedText("\u001b[?1049l\u001b[?1h");
            Pump(80);
            Require(Row(first, "primary witness") && first.ScreenBuffer.ApplicationCursorKeys &&
                !second.ScreenBuffer.ApplicationCursorKeys, "primary application restored with peer still ordinary");
            FocusByPointer(b);
            Press(Key.Home, PhysicalKey.Home);
            Press(Key.End, PhysicalKey.End);
            WaitFor(() => sinkB.Text.Length >= csi.Length, "new ordinary peer receives actual endpoints");
            Require(Owns(b) && !a.IsFocused && sinkB.Text == csi && sinkA.Text == expectedA && Inert(first) && Inert(second),
                "new peer gets exact CSI without changing former application terminal");
            FocusByPointer(a);
            first.ScreenBuffer.FeedText("\u001b[?1l");
            Pump(80);
            Press(Key.Home, PhysicalKey.Home);
            Press(Key.End, PhysicalKey.End);
            expectedA += csi;
            WaitFor(() => sinkA.Text.Length >= expectedA.Length, "former pane restored to ordinary mode");
            Require(Owns(a) && sinkA.Text == expectedA && sinkB.Text == csi && !first.ScreenBuffer.ApplicationCursorKeys &&
                Row(first, "primary witness"), "normal mode and exact primary witness restored, peer unchanged");
            Console.WriteLine("native terminal Home/End accepted: exact Linux local application SS3 and normal CSI, actual VT modes, modified and peer ownership unchanged, inert bytes only");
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
        void FocusByPointer(TerminalCanvas canvas)
        {
            var at = canvas.TranslatePoint(new Point(30, 30), window)!.Value;
            Require(window.InputHitTest(at) is Visual hit && (ReferenceEquals(hit, canvas) || canvas.IsVisualAncestorOf(hit)),
                "actual owned physical pointer target");
            window.MouseMove(at); window.MouseDown(at, MouseButton.Left); window.MouseUp(at, MouseButton.Left); Pump(80);
            Require(Owns(canvas), "actual clicked terminal receives focus");
        }
        void Press(Key key, PhysicalKey physical, RawInputModifiers modifiers = RawInputModifiers.None)
        {
            window.KeyPress(key, modifiers, physical, null);
            window.KeyRelease(key, modifiers, physical, null);
            Pump(65);
        }
    }
}
