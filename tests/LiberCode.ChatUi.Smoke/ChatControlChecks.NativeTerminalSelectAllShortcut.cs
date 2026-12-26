using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Input.Raw;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using LiberCode.Controls;
using LiberCode.Core.Terminal;
using LiberCode.ViewModels;
using SkiaSharp;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Frozen T3 surface.ts onKeyDown: Ctrl+Shift+A selects retained terminal
    // text on Linux; ordinary Ctrl+A stays shell input. This fixture is
    // functional native evidence, not an additional frozen test row.
    internal static void NativeTerminalSelectAllShortcut()
    {
        Require(OperatingSystem.IsLinux(), "Linux native terminal keyboard only");
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const RawInputModifiers select = RawInputModifiers.Control | RawInputModifiers.Shift;
        const string sentinel = "untouched clipboard";
        var rows = Enumerable.Range(0, 64).Select(i => i == 38 ? "" : i == 39 ? "body\u00A0" : $"selected row {i}").ToArray();
        var expected = string.Join("\n", rows);
        using var first = new TerminalTab("keyboard-all-a", "Fixture A", "");
        using var peer = new TerminalTab("keyboard-all-b", "Fixture B", "");
        using var aSink = new FaultingFrameSink();
        using var bSink = new FaultingFrameSink();
        using var aSession = Attach(first, aSink);
        using var bSession = Attach(peer, bSink);
        var a = new TerminalCanvas { Session = first };
        var b = new TerminalCanvas { Session = peer };
        var panels = new Grid { RowDefinitions = new RowDefinitions("*,*"), Children = { a, b } };
        Grid.SetRow(b, 1);
        var window = new Window { Width = 700, Height = 560, Content = panels };
        window.Show(); window.Activate();
        var focusPresses = 0;
        try
        {
            Pump(180);
            first.ScreenBuffer.FeedText(string.Join("\r\n", rows.Select(row => row + "  ")));
            peer.ScreenBuffer.FeedText("independent peer output");
            Pump(80);
            Focus(a);
            var point = Hit(a);
            window.MouseWheel(point, new Vector(0, 4), default);
            Pump(90);
            var offset = Offset(a);
            Require(Owns(a) && offset > 0 && first.ScreenBuffer.ScrollbackCount > offset &&
                Offset(b) == 0 && aSink.Text == "" && bSink.Text == "",
                "actual focused owner with offscreen primary history and untouched peer");
            var clipboard = window.Clipboard ?? throw new InvalidOperationException("missing isolated clipboard");
            clipboard.SetTextAsync(sentinel).GetAwaiter().GetResult();
            MenuSelectAll();
            Copy();
            Require(Read() == expected && Offset(a) == offset && aSink.Text == "" && bSink.Text == "",
                "existing real context select all and explicit copy return complete primary history");
            Focus(a);
            clipboard.SetTextAsync(sentinel).GetAwaiter().GetResult();
            Copy();
            Require(Read() == sentinel && Owns(a) && Offset(a) == offset && Offset(b) == 0 &&
                aSink.Text == "" && bSink.Text == "", "physical click clears former menu selection before keyboard-only witness");
            var beforePaint = Paint();
            Console.WriteLine("native terminal keyboard select all preflight: real menu copy positive, physical cleared selection, owned history and silent peer");
            Press(Key.A, select, PhysicalKey.A, "A");
            var afterPaint = Paint();
            var selectedWithoutCopy = Read() == sentinel;
            Copy();
            Require(selectedWithoutCopy && Read() == expected && afterPaint.Primary != beforePaint.Primary && afterPaint.Peer == beforePaint.Peer &&
                Offset(a) == offset && Offset(b) == 0 && Owns(a) && aSink.Text == "" && bSink.Text == "",
                "native terminal keyboard select all red: Ctrl+Shift+A must locally select retained history without copy or input");

            clipboard.SetTextAsync(sentinel).GetAwaiter().GetResult();
            first.ScreenBuffer.FeedText("\u001b[?1049hAlt first\r\nAlt last");
            Pump(80);
            Copy();
            Require(Read() == sentinel, "a retired primary selection cannot copy through the alternate screen");
            Press(Key.A, select, PhysicalKey.A, "A");
            Require(Read() == sentinel, "alternate keyboard selection itself leaves clipboard alone");
            Copy();
            Require(Read() == "Alt first\nAlt last" && aSink.Text == "" && bSink.Text == "",
                "alternate keyboard selection copies only the current screen with explicit copy");

            Focus(b);
            clipboard.SetTextAsync(sentinel).GetAwaiter().GetResult();
            Copy();
            Require(Read() == sentinel && Owns(b), "changing focus never transfers the first canvas selection to its peer");
            Press(Key.A, select, PhysicalKey.A, "A");
            Copy();
            Require(Read() == "independent peer output" && Owns(b) && aSink.Text == "" && bSink.Text == "",
                "fresh physical peer selection remains independent");

            Focus(a);
            clipboard.SetTextAsync(sentinel).GetAwaiter().GetResult();
            Press(Key.A, select | RawInputModifiers.Alt, PhysicalKey.A, "A");
            Press(Key.ImeProcessed, select, PhysicalKey.A, "A");
            Copy();
            Require(Read() == sentinel && aSink.Text == "" && bSink.Text == "",
                "mixed modifiers and processed IME events cannot create keyboard selection");
            Press(Key.A, select, PhysicalKey.A, "A");
            a.Session = null;
            Pump(80);
            a.Session = first;
            Pump(80);
            Focus(a);
            Copy();
            Require(Read() == sentinel, "rebind retires retained keyboard selection even for the same tab");

            Press(Key.A, RawInputModifiers.Control, PhysicalKey.A, "a");
            WaitFor(() => aSink.Text == "\u0001", "ordinary physical Ctrl+A still reaches the exact shell endpoint");
            Require(bSink.Text == "" && Read() == sentinel && Owns(a),
                "ordinary Ctrl+A does not select or copy and leaves peer input untouched");
            Console.WriteLine("native terminal keyboard select all accepted: exact retained history paint and explicit copy, alternate/peer/rebind/IME isolation, ordinary Ctrl+A shell input");

            string? Read() => clipboard.TryGetTextAsync().GetAwaiter().GetResult();
            void Copy() => Press(Key.C, select, PhysicalKey.C, "C");
            void MenuSelectAll()
            {
                var hit = Hit(a);
                window.MouseMove(hit);
                window.MouseDown(hit, MouseButton.Right);
                window.MouseUp(hit, MouseButton.Right);
                ContextMenu? menu = null;
                WaitFor(() => (menu = window.OpenedPopups.Select(item => item.Child).OfType<ContextMenu>()
                    .SingleOrDefault(candidate => candidate.IsOpen)) is not null &&
                    ReferenceEquals(menu, a.ContextMenu), "actual primary terminal context menu mounts");
                var action = menu!.Items.OfType<MenuItem>().Single(item => item.Name == "TerminalSelectAll");
                var popup = TopLevel.GetTopLevel(action)!;
                var location = action.TranslatePoint(new Point(action.Bounds.Width / 2, action.Bounds.Height / 2), popup)!.Value;
                Require(popup.InputHitTest(location) is Visual actual && (ReferenceEquals(actual, action) || action.IsVisualAncestorOf(actual)),
                    "the real Select all menu item owns the measured hit");
                popup.MouseMove(location);
                popup.MouseDown(location, MouseButton.Left);
                popup.MouseUp(location, MouseButton.Left);
                WaitFor(() => !menu.IsOpen && Owns(a), "physical menu click restores exact primary focus");
            }
            (SKColor Primary, SKColor Peer) Paint()
            {
                using var frame = window.CaptureRenderedFrame() ?? throw new InvalidOperationException("missing native terminal frame");
                using var bytes = new MemoryStream();
                frame.Save(bytes, PngBitmapEncoderOptions.Default);
                using var pixels = SKBitmap.Decode(bytes.ToArray()) ?? throw new InvalidOperationException("missing native terminal pixels");
                return (Sample(a), Sample(b));
                SKColor Sample(TerminalCanvas canvas)
                {
                    var width = (double)typeof(TerminalCanvas).GetField("_cellWidth", hidden)!.GetValue(canvas)!;
                    var height = (double)typeof(TerminalCanvas).GetField("_cellHeight", hidden)!.GetValue(canvas)!;
                    var at = canvas.TranslatePoint(new Point(14 + 22.5 * width, 10 + height / 2), window)!.Value;
                    Require(ReferenceEquals(window.InputHitTest(at), canvas), "actual selection sample belongs to exact terminal");
                    return pixels.GetPixel((int)(at.X * window.RenderScaling), (int)(at.Y * window.RenderScaling));
                }
            }
        }
        finally { window.Close(); }

        Point Hit(TerminalCanvas canvas)
        {
            var point = canvas.TranslatePoint(new Point(32, 30), window)!.Value;
            Require(ReferenceEquals(window.InputHitTest(point), canvas), "physical canvas pointer hit is exact");
            return point;
        }
        void Focus(TerminalCanvas canvas)
        {
            // Distinct physically owned points avoid double-click selection
            // when a previous actual focus/clear click was only moments ago.
            var point = canvas.TranslatePoint(new Point(50 + focusPresses++ * 18, 30), window)!.Value;
            Require(ReferenceEquals(window.InputHitTest(point), canvas), "distinct physical focus point belongs to exact canvas");
            window.MouseMove(point); window.MouseDown(point, MouseButton.Left); window.MouseUp(point, MouseButton.Left);
            Pump(80);
            Require(Owns(canvas), "physical canvas owns actual focus manager");
        }
        bool Owns(TerminalCanvas canvas) => window.IsActive && canvas.IsFocused &&
            ReferenceEquals(window.FocusManager?.GetFocusedElement(), canvas) && canvas.IsEffectivelyVisible;
        int Offset(TerminalCanvas canvas) => (int)typeof(TerminalCanvas).GetField("_scrollOffset", hidden)!.GetValue(canvas)!;
        void Press(Key key, RawInputModifiers modifiers, PhysicalKey physical, string symbol)
        {
            window.KeyPress(key, modifiers, physical, symbol);
            window.KeyRelease(key, modifiers, physical, symbol);
            Pump(80);
        }
        static InteractivePtySession Attach(TerminalTab tab, FaultingFrameSink sink)
        {
            var plan = ControlledSshPtyPlan.Prepare(Environment.ProcessPath!, AppContext.BaseDirectory,
                "offline-fixture", "/fixture", registered: true)!;
            var constructor = typeof(InteractivePtySession).GetConstructor(hidden, null,
                [typeof(string), typeof(ControlledSshPtyPlan), typeof(ITerminalPtyTransport), typeof(byte[]), typeof(VtScreenBuffer)], null)!;
            var session = (InteractivePtySession)constructor.Invoke([tab.Id, plan, sink, Array.Empty<byte>(), tab.ScreenBuffer]);
            typeof(TerminalTab).GetField("_ptySession", hidden)!.SetValue(tab, Task.FromResult(session));
            return session;
        }
    }
}
