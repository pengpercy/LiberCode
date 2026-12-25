using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using LiberCode.Controls;
using LiberCode.Core.Terminal;
using LiberCode.ViewModels;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Linux local plain Insert only. The existing native clipboard shortcuts
    // and exact modified Insert are retained, with no real PTY or network.
    internal static void NativeTerminalPlainInsert()
    {
        Require(OperatingSystem.IsLinux(), "Linux native local terminal keyboard only");
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string clipboardText = "Inert clipboard witness", insert = "\u001b[2~", modified = "\u001b[2;7~";
        using var first = new TerminalTab("plain-insert-first", "Fixture A", "");
        using var second = new TerminalTab("plain-insert-second", "Fixture B", "");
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
            var clipboard = window.Clipboard ?? throw new InvalidOperationException("Missing inert native clipboard");
            clipboard.SetTextAsync(clipboardText).GetAwaiter().GetResult();
            FocusByPointer(a);
            Require(window.IsActive && Owns(a) && !b.IsFocused && Inert(first) && Inert(second) &&
                ReferenceEquals(a.Session, first) && ReferenceEquals(b.Session, second) &&
                sinkA.Text.Length == 0 && sinkB.Text.Length == 0 && ClipboardExact(),
                "actual focused canvas, silent peer and exact inert clipboard");
            Press(Key.Tab, PhysicalKey.Tab);
            Press(Key.Up, PhysicalKey.ArrowUp);
            const string preflight = "\t\u001b[A";
            WaitFor(() => sinkA.Text.Length >= preflight.Length, "ordinary keys prove actual endpoint");
            Require(sinkA.Text == preflight && sinkB.Text.Length == 0 && Owns(a) && ClipboardExact(),
                "ordinary Tab and Up reach exact owned route, clipboard unchanged");
            Console.WriteLine("native terminal plain Insert preflight: actual owned local canvas, exact ordinary Tab/Up bytes, silent peer and inert clipboard");
            Press(Key.Insert, PhysicalKey.Insert);
            Pump(120);
            Require(Owns(a) && !b.IsFocused && sinkB.Text.Length == 0 && ClipboardExact() &&
                Inert(first) && Inert(second), "actual plain Insert remains owned without clipboard effect");
            if (sinkA.Text == preflight)
                throw new InvalidOperationException("native terminal plain Insert red: actual focused unmodified Insert emits no local terminal frame");
            var expectedA = preflight + insert;
            Require(sinkA.Text == expectedA, "plain Insert produces exactly CSI 2~ once, never the clipboard text");

            // Existing explicitly modified routes remain distinct.
            Press(Key.Insert, PhysicalKey.Insert, RawInputModifiers.Control);
            Press(Key.Insert, PhysicalKey.Insert, RawInputModifiers.Shift | RawInputModifiers.Alt);
            Pump(120);
            Require(sinkA.Text == expectedA && sinkB.Text.Length == 0 && Owns(a) && ClipboardExact(),
                "empty Ctrl+Insert and extra-modified Shift+Insert remain silent");
            Press(Key.Insert, PhysicalKey.Insert, RawInputModifiers.Shift);
            expectedA += clipboardText;
            WaitFor(() => sinkA.Text.Length >= expectedA.Length, "existing native Shift+Insert pastes inert clipboard");
            Require(sinkA.Text == expectedA && sinkB.Text.Length == 0 && Owns(a) && ClipboardExact(),
                "exact Shift+Insert remains clipboard text rather than plain CSI");
            Press(Key.Insert, PhysicalKey.Insert, RawInputModifiers.Control | RawInputModifiers.Alt);
            expectedA += modified;
            WaitFor(() => sinkA.Text.Length >= expectedA.Length, "existing exact Ctrl+Alt+Insert reaches local endpoint");
            Require(sinkA.Text == expectedA && sinkB.Text.Length == 0 && Owns(a) && ClipboardExact(),
                "existing exact modified CSI 2;7~ is unchanged");

            first.ScreenBuffer.FeedText("primary witness");
            Pump(70);
            Require(Row(first, "primary witness"), "actual primary VT original witness");
            first.ScreenBuffer.FeedText("\u001b[?1049h\u001b[?1halt screen witness");
            Pump(80);
            Require(Row(first, "alt screen witness") && first.ScreenBuffer.ApplicationCursorKeys,
                "actual alternate screen and application cursor mode");
            Press(Key.Insert, PhysicalKey.Insert);
            expectedA += insert;
            WaitFor(() => sinkA.Text.Length >= expectedA.Length, "alternate VT plain Insert reaches endpoint");
            Require(sinkA.Text == expectedA && sinkB.Text.Length == 0 && Owns(a) && ClipboardExact(),
                "alternate screen exact unmodified Insert remains one standard frame");
            first.ScreenBuffer.FeedText("\u001b[?1049l\u001b[?1l");
            Pump(80);
            Require(Row(first, "primary witness") && !first.ScreenBuffer.ApplicationCursorKeys,
                "normal cursor and primary screen restore");
            FocusByPointer(b);
            Press(Key.Insert, PhysicalKey.Insert);
            WaitFor(() => sinkB.Text.Length >= insert.Length, "new peer owns its actual plain Insert");
            Require(Owns(b) && !a.IsFocused && sinkB.Text == insert && sinkA.Text == expectedA &&
                ClipboardExact() && Inert(first) && Inert(second),
                "new peer receives one exact frame, prior canvas and clipboard unchanged");
            Console.WriteLine("native terminal plain Insert accepted: exact Linux CSI 2~, existing copy paste and modified CSI unchanged, actual alternate mode and peer ownership, inert bytes only");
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
        bool ClipboardExact() => window.Clipboard?.TryGetTextAsync().GetAwaiter().GetResult() == clipboardText;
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
