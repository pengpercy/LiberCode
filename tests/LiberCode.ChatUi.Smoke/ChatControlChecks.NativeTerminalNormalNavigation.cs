using System.Reflection;
using System.Text;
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
    // Exact frozen surface.test.ts:272–288: ordinary shell navigation,
    // not a text selection. Linux native focused local input only, with
    // independent inert frame recorders, no process or PTY is started.
    internal static void NativeTerminalNormalNavigation()
    {
        Require(OperatingSystem.IsLinux(), "Linux native local terminal keyboard only");
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        using var first = new TerminalTab("normal-navigation-first", "Fixture A", "");
        using var peer = new TerminalTab("normal-navigation-peer", "Fixture B", "");
        using var sink = new PasteFrameRecorder();
        using var peerSink = new PasteFrameRecorder();
        using var firstSession = Attach(first, sink);
        using var peerSession = Attach(peer, peerSink);
        var a = new TerminalCanvas { Session = first };
        var b = new TerminalCanvas { Session = peer };
        var panes = new Grid { RowDefinitions = new RowDefinitions("*,*"), Children = { a, b } };
        Grid.SetRow(b, 1);
        var window = new Window { Width = 700, Height = 560, Content = panes };
        window.Show(); window.Activate();
        try
        {
            Pump(180);
            first.ScreenBuffer.FeedText("ordinary source row");
            peer.ScreenBuffer.FeedText("independent peer row");
            Pump(70);
            var pos = a.TranslatePoint(new Point(30, 30), window)!.Value;
            Require(window.InputHitTest(pos) is Visual hit && (ReferenceEquals(hit, a) || a.IsVisualAncestorOf(hit)),
                "physical click belongs to the mounted input owner");
            window.MouseMove(pos); window.MouseDown(pos, MouseButton.Left); window.MouseUp(pos, MouseButton.Left);
            Pump(80);
            Require(Owns() && Normal() && Inert(first) && Inert(peer) &&
                NoSelection(a, first) && NoSelection(b, peer) && sink.Frames.IsEmpty && peerSink.Frames.IsEmpty,
                "actual focused owner, normal cursor mode, no selection and silent peer");
            var originalA = Screen(first);
            var originalB = Screen(peer);

            // Keep the frozen literal sequence and exact data boundaries.
            (Key Key, PhysicalKey Physical, RawInputModifiers Modifiers, string? Symbol, string Frame)[] vectors =
            [
                (Key.A, PhysicalKey.A, RawInputModifiers.Control, "a", "\x01"),
                (Key.PageUp, PhysicalKey.PageUp, RawInputModifiers.None, null, "\x1b[5~"),
                (Key.PageDown, PhysicalKey.PageDown, RawInputModifiers.None, null, "\x1b[6~"),
                (Key.Home, PhysicalKey.Home, RawInputModifiers.None, null, "\x1b[H"),
                (Key.End, PhysicalKey.End, RawInputModifiers.None, null, "\x1b[F")
            ];
            for (var i = 0; i < vectors.Length; ++i)
            {
                var v = vectors[i];
                window.KeyPress(v.Key, v.Modifiers, v.Physical, v.Symbol);
                window.KeyRelease(v.Key, v.Modifiers, v.Physical, v.Symbol);
                var count = i + 1;
                WaitFor(() => sink.Frames.Count >= count, $"physical {v.Key} reaches exact owned terminal endpoint");
                Pump(60);
                var frames = sink.Frames.ToArray();
                Require(frames.Length == count &&
                    frames.Select((frame, index) => frame.SequenceEqual(Encoding.UTF8.GetBytes(vectors[index].Frame))).All(exact => exact) &&
                    peerSink.Frames.IsEmpty && Owns() && Normal() && NoSelection(a, first) && NoSelection(b, peer) &&
                    Screen(first) == originalA && Screen(peer) == originalB && Inert(first) && Inert(peer),
                    $"frozen vector {v.Key}: one exact frame, no select/copy, peer and screen unchanged");
            }
            Pump(140);
            Require(sink.Frames.Count == vectors.Length && peerSink.Frames.IsEmpty &&
                NoSelection(a, first) && NoSelection(b, peer) && Owns(),
                "all five literal frozen frames exactly once, no terminal selection or peer input");
            Console.WriteLine("native terminal normal navigation accepted: exact Ctrl+A PageUp PageDown Home End frames, no selection, owned local inert endpoint and silent peer");
        }
        finally { window.Close(); }

        bool Owns() => window.IsActive && a.IsFocused && a.IsEffectivelyVisible && !b.IsFocused &&
            ReferenceEquals(window.FocusManager?.GetFocusedElement(), a) &&
            ReferenceEquals(a.Session, first) && ReferenceEquals(b.Session, peer);
        bool Normal() => !first.ScreenBuffer.ApplicationCursorKeys && !peer.ScreenBuffer.ApplicationCursorKeys &&
            first.ScreenBuffer.ScrollbackCount == 0 && peer.ScreenBuffer.ScrollbackCount == 0;
        static string Screen(TerminalTab tab) => string.Join('\n', tab.ScreenBuffer.GetSnapshot(0).Lines.Select(line =>
            new string(line.Select(cell => cell.Char).ToArray())));
        static bool NoSelection(TerminalCanvas canvas, TerminalTab tab) =>
            typeof(TerminalCanvas).GetMethod("CaptureTerminalSelection", hidden)!.Invoke(canvas, [tab]) is null &&
            typeof(TerminalCanvas).GetField("_retainedSelection", hidden)!.GetValue(canvas) is null &&
            !(bool)typeof(TerminalCanvas).GetField("_selecting", hidden)!.GetValue(canvas)!;
        static bool Inert(TerminalTab tab) => tab.RemoteHost is null && tab.WorkingDirectory is null &&
            typeof(TerminalTab).GetField("_session", hidden)!.GetValue(tab) is null;
        static InteractivePtySession Attach(TerminalTab tab, PasteFrameRecorder recorder)
        {
            var plan = ControlledSshPtyPlan.Prepare(Environment.ProcessPath!, AppContext.BaseDirectory,
                "offline-fixture", "/fixture", registered: true)!;
            var ctor = typeof(InteractivePtySession).GetConstructor(hidden, null,
                [typeof(string), typeof(ControlledSshPtyPlan), typeof(ITerminalPtyTransport), typeof(byte[]), typeof(VtScreenBuffer)], null)!;
            var session = (InteractivePtySession)ctor.Invoke([tab.Id, plan, recorder, Array.Empty<byte>(), tab.ScreenBuffer]);
            typeof(TerminalTab).GetField("_ptySession", hidden)!.SetValue(tab, Task.FromResult(session));
            return session;
        }
    }
}
