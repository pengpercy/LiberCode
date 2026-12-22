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
    internal static void NativeTerminalAltVertical()
    {
        Require(OperatingSystem.IsLinux(), "Linux keyboard routing only");
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        using var first = new TerminalTab("first", "Fixture A", "");
        using var second = new TerminalTab("second", "Fixture B", "");
        using var sinkA = new FaultingFrameSink();
        using var sinkB = new FaultingFrameSink();
        using var sessionA = Attach(first, sinkA);
        using var sessionB = Attach(second, sinkB);
        var a = new TerminalCanvas { Session = first };
        var b = new TerminalCanvas { Session = second };
        var panes = new Grid { RowDefinitions = new RowDefinitions("*,*"), Children = { a, b } };
        Grid.SetRow(b, 1);
        var window = new Window { Width = 700, Height = 560, Content = panes };
        window.Show();
        try
        {
            Pump(180);
            FocusByPointer(a);
            Require(sinkA.Text.Length == 0 && sinkB.Text.Length == 0 && a.IsFocused && !b.IsFocused,
                "Terminal Alt preflight: first real terminal owns focus and both inert byte sinks are silent.");
            Console.WriteLine("Terminal Alt preflight: first real terminal owns focus and both inert byte sinks are silent.");
            KeyInput(Key.Up, PhysicalKey.ArrowUp, RawInputModifiers.Alt);
            WaitFor(() => sinkA.Text.Length != 0, "First terminal key reaches its inert sink.");
            Require(sinkA.Text == "\u001b[1;3A" && sinkB.Text.Length == 0,
                "W1221 red: Linux terminal Alt+Up sends exact CSI 1;3A only to its focused pane.");

            first.ScreenBuffer.FeedText("\u001b[?1h");
            KeyInput(Key.Down, PhysicalKey.ArrowDown, RawInputModifiers.Alt);
            KeyInput(Key.Up, PhysicalKey.ArrowUp, RawInputModifiers.None);
            KeyInput(Key.Down, PhysicalKey.ArrowDown, RawInputModifiers.Control);
            KeyInput(Key.Left, PhysicalKey.ArrowLeft, RawInputModifiers.Alt);
            KeyInput(Key.Up, PhysicalKey.ArrowUp, RawInputModifiers.Meta);
            const string expectedA = "\u001b[1;3A\u001b[1;3B\u001bOA\u001b[1;5B\u001bb\u001bOA";
            WaitFor(() => sinkA.Text.Length >= expectedA.Length, "Owned terminal delivered ordinary and modified follow-up keys.");
            Require(sinkA.Text == expectedA && sinkB.Text.Length == 0,
                "DECCKM, exact Ctrl, Alt word motion and OS Meta fallback remain independent.");

            FocusByPointer(b);
            KeyInput(Key.Up, PhysicalKey.ArrowUp, RawInputModifiers.Alt);
            WaitFor(() => sinkB.Text.Length != 0, "Second focused terminal now owns the key.");
            Require(b.IsFocused && !a.IsFocused && sinkB.Text == "\u001b[1;3A" && sinkA.Text == expectedA,
                "Changing real focus delivers the chord only to the other terminal.");
            Console.WriteLine("Terminal Alt accepted: exact Linux Alt vertical bytes, ordinary guards and pane focus routing.");
        }
        finally { window.Close(); }

        static InteractivePtySession Attach(TerminalTab tab, FaultingFrameSink sink)
        {
            // Inert in-memory sink only: neither the synthetic plan nor a shell starts.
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
                "Measured pointer press belongs to the requested terminal canvas.");
            window.MouseMove(point);
            window.MouseDown(point, MouseButton.Left);
            window.MouseUp(point, MouseButton.Left);
            Pump(80);
        }

        void KeyInput(Key key, PhysicalKey physical, RawInputModifiers mods)
        {
            window.KeyPress(key, mods, physical, null);
            window.KeyRelease(key, mods, physical, null);
            Pump(65);
        }
    }
}
