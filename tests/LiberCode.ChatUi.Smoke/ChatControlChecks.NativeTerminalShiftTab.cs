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
    // Linux native xterm-256color reverse-tab only, no Kitty, physical PTY,
    // remote transport or web keyboard parity claim.
    internal static void NativeTerminalShiftTab()
    {
        Require(OperatingSystem.IsLinux(), "Linux native keyboard routing only");
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        using var first = new TerminalTab("shift-tab-first", "Fixture A", "");
        using var second = new TerminalTab("shift-tab-second", "Fixture B", "");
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
            Require(window.IsActive && a.IsFocused && !b.IsFocused && ReferenceEquals(a.Session, first) &&
                ReferenceEquals(b.Session, second) && sinkA.Text.Length == 0 && sinkB.Text.Length == 0 &&
                Inert(first) && Inert(second), "actual local terminal focus and two inert endpoints are owned and silent");
            Press(RawInputModifiers.None);
            WaitFor(() => sinkA.Text.Length != 0, "ordinary Tab reaches the actual first terminal endpoint");
            Require(sinkA.Text == "\t" && sinkB.Text.Length == 0 && a.IsFocused && Inert(first) && Inert(second),
                "real ordinary Tab produces one forward byte in the focused terminal, no peer input");
            Console.WriteLine("native terminal Shift+Tab preflight: actual focused local canvas sends exactly one ordinary Tab to its inert endpoint; peer silent");
            Press(RawInputModifiers.Shift);
            WaitFor(() => sinkA.Text.Length > 1, "actual Shift+Tab reaches the same owned endpoint");
            Require(a.IsFocused && !b.IsFocused && sinkB.Text.Length == 0 && Inert(first) && Inert(second),
                "actual reverse-tab gesture stays in the same terminal and never reaches the peer");
            if (sinkA.Text == "\t\t")
                throw new InvalidOperationException("native terminal Shift+Tab red: real focused reverse-tab wrongly emits a second ordinary Tab byte");
            const string reverse = "\u001b[Z";
            var expected = "\t" + reverse;
            Require(sinkA.Text == expected, "exact Shift+Tab produces only CSI Z, no extra Tab or duplicate bytes");

            // Explicit other modifiers retain their existing routing, without
            // accidentally entering the exact Shift-only branch.
            Press(RawInputModifiers.Control | RawInputModifiers.Shift);
            Press(RawInputModifiers.Alt | RawInputModifiers.Shift);
            expected += "\t\t";
            WaitFor(() => sinkA.Text.Length >= expected.Length, "existing other-modifier Tab routing settles");
            Require(sinkA.Text == expected && sinkB.Text.Length == 0 && a.IsFocused,
                "Ctrl+Shift+Tab and Alt+Shift+Tab remain their prior ordinary byte, not reverse-tab");

            // Exercise real normal/alternate screen transitions and application
            // cursor mode in the same VT; reverse-tab is independent of them.
            first.ScreenBuffer.FeedText("primary witness");
            Pump(70);
            Require(Row(first, "primary witness"), "actual primary VT contains its original visible witness");
            first.ScreenBuffer.FeedText("\u001b[?1049h\u001b[?1halt screen witness");
            Pump(80);
            Require(Row(first, "alt screen witness") && first.ScreenBuffer.ApplicationCursorKeys,
                "actual alternate screen and application cursor mode are active");
            Press(RawInputModifiers.Shift); Press(RawInputModifiers.None);
            expected += reverse + "\t";
            WaitFor(() => sinkA.Text.Length >= expected.Length, "alternate-screen Tab and reverse-tab arrive");
            Require(sinkA.Text == expected && sinkB.Text.Length == 0 && a.IsFocused,
                "alternate mode keeps exact reverse-tab and ordinary Tab without peer input");
            first.ScreenBuffer.FeedText("\u001b[?1049l\u001b[?1l");
            Pump(80);
            Require(Row(first, "primary witness") && !first.ScreenBuffer.ApplicationCursorKeys,
                "actual primary screen and normal cursor mode return unchanged");
            FocusByPointer(b);
            Press(RawInputModifiers.None); Press(RawInputModifiers.Shift);
            WaitFor(() => sinkB.Text.Length >= 4, "new focused peer independently receives Tab and reverse-tab");
            Require(b.IsFocused && !a.IsFocused && sinkB.Text == "\t" + reverse && sinkA.Text == expected &&
                Inert(first) && Inert(second), "real pane focus routes exact Tab/CSI Z only to its current owned local endpoint");
            Console.WriteLine("native terminal Shift+Tab accepted: exact Linux CSI Z and ordinary Tab, other modifiers unchanged, real normal/alternate VT and focused peer ownership, inert bytes only");
        }
        finally { window.Close(); }

        static bool Row(TerminalTab tab, string text) =>
            new string(tab.ScreenBuffer.GetSnapshot(0).Lines[0].Take(text.Length).Select(cell => cell.Char).ToArray()) == text;

        static bool Inert(TerminalTab tab) => tab.RemoteHost is null && tab.WorkingDirectory is null &&
            typeof(TerminalTab).GetField("_session", hidden)!.GetValue(tab) is null;

        static InteractivePtySession Attach(TerminalTab tab, FaultingFrameSink sink)
        {
            // Existing inert byte sink pattern; the synthetic plan never starts
            // any process, SSH, shell, provider or physical PTY.
            var plan = ControlledSshPtyPlan.Prepare(Environment.ProcessPath!, AppContext.BaseDirectory,
                "offline-fixture", "/fixture", registered: true)!;
            var ctor = typeof(InteractivePtySession).GetConstructor(hidden, null,
                [typeof(string), typeof(ControlledSshPtyPlan), typeof(ITerminalPtyTransport), typeof(byte[]), typeof(VtScreenBuffer)], null)!;
            var session = (InteractivePtySession)ctor.Invoke([tab.Id, plan, sink, Array.Empty<byte>(), tab.ScreenBuffer]);
            typeof(TerminalTab).GetField("_ptySession", hidden)!.SetValue(tab, Task.FromResult(session));
            return session;
        }

        void FocusByPointer(TerminalCanvas canvas)
        {
            var point = canvas.TranslatePoint(new Point(30, 30), window)!.Value;
            Require(window.InputHitTest(point) is Visual hit && (ReferenceEquals(hit, canvas) || canvas.IsVisualAncestorOf(hit)),
                "actual pointer hit belongs to requested terminal canvas");
            window.MouseMove(point); window.MouseDown(point, MouseButton.Left); window.MouseUp(point, MouseButton.Left); Pump(80);
        }

        void Press(RawInputModifiers modifiers)
        {
            window.KeyPress(Key.Tab, modifiers, PhysicalKey.Tab, null);
            window.KeyRelease(Key.Tab, modifiers, PhysicalKey.Tab, null);
            Pump(65);
        }
    }
}
