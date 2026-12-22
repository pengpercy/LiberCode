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
    internal static void NativeTerminalShiftPaging(bool contextBottom = false)
    {
        CheckTerminalShiftPaging(contextBottom);
        if (contextBottom) CheckTerminalShiftPaging(contextBottom: false, contextSelectAll: true);
    }

    private static void CheckTerminalShiftPaging(bool contextBottom, bool contextSelectAll = false)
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
            var offset = typeof(TerminalCanvas).GetField("_scrollOffset", hidden)!;
            int Offset(TerminalCanvas canvas) => (int)offset.GetValue(canvas)!;
            first.ScreenBuffer.FeedText(string.Join("\r\n", Enumerable.Range(0, 300).Select(i => $"row {i}")));
            Pump(80);
            // Confirm the fixture has more than one page: otherwise clamping
            // would hide an incorrect one-row overlap on the first key press.
            var page = first.ScreenBuffer.GetSnapshot(0).Rows;
            var history = first.ScreenBuffer.ScrollbackCount;
            Require(a.IsFocused && !b.IsFocused && page > 1 && history > page && Offset(a) == 0,
                "Paging requires the focused terminal to have more than one full primary page of history.");
            if (contextSelectAll)
            {
                // Replace the paging sentinel with exactly-owned synthetic history and a live row.
                first.ScreenBuffer.ClearAll();
                var textRows = Enumerable.Range(0, 64).Select(i => i == 38 ? "" :
                    i == 39 ? "body\u00A0" : $"selected row {i}").ToArray();
                var expected = string.Join("\n", textRows);
                first.ScreenBuffer.FeedText(string.Join("\r\n", textRows.Select(line => line + "  ")));
                second.ScreenBuffer.FeedText("unrelated terminal\r\npeer output");
                Pump(80);
                var point = a.TranslatePoint(new Point(32, 30), window)!.Value;
                Require(ReferenceEquals(window.InputHitTest(point), a) && first.ScreenBuffer.ScrollbackCount > page,
                    "physical terminal menu hit owns multiple pages of primary retained history");
                window.MouseWheel(point, new Vector(0, 4), default);
                Pump(90);
                var beforeSelection = Offset(a);
                Require(beforeSelection > 0 && beforeSelection < first.ScreenBuffer.ScrollbackCount &&
                    !HasVisibleBufferRow(beforeSelection, textRows[0]) && !HasVisibleBufferRow(beforeSelection, textRows[^1]) && HasVisibleBufferRow(0, textRows[^1]),
                    "the oldest row is offscreen while the independently painted live frame includes the final row");
                var clipboard = window.Clipboard ?? throw new InvalidOperationException("Missing isolated headless clipboard.");
                const string sentinel = "untouched terminal clipboard";
                clipboard.SetTextAsync(sentinel).GetAwaiter().GetResult();
                var beforePaint = SelectionPaint();
                SelectAll();
                WaitFor(() =>
                {
                    var afterPaint = SelectionPaint();
                    return afterPaint.Primary != beforePaint.Primary && afterPaint.Peer == beforePaint.Peer;
                }, "the actual native frame highlights the visible intersection only in the selected terminal");
                Require(ClipboardText() == sentinel && Offset(a) == beforeSelection && Offset(b) == 0,
                    "selection itself does not copy, scroll or affect a peer");
                KeyInput(Key.PageUp, PhysicalKey.PageUp, RawInputModifiers.Shift);
                Require(Offset(a) > beforeSelection && Offset(b) == 0 && ClipboardText() == sentinel &&
                    sinkA.Text.Length == 0 && sinkB.Text.Length == 0,
                    "local paging changes only the viewport without dropping the retained selection or sending a key");
                CopyExistingShortcut();
                WaitFor(() => ClipboardText() == expected, "the selected retained primary rows copy exactly through the native shortcut");
                Require(sinkA.Text.Length == 0 && sinkB.Text.Length == 0,
                    "selection and copying send no terminal input");

                clipboard.SetTextAsync(sentinel).GetAwaiter().GetResult();
                first.ScreenBuffer.FeedText("\u001b[?1049hAlt first\r\nAlt last");
                Pump(80);
                Require(HasVisibleBufferRow(0, "Alt first") && !HasVisibleBufferRow(0, textRows[^1]),
                    "the same canvas now paints only its independent alternate screen");
                CopyExistingShortcut();
                Require(ClipboardText() == sentinel, "a retired primary selection cannot export through the alternate screen");
                SelectAll();
                Require(ClipboardText() == sentinel, "alternate selection does not itself write clipboard text");
                CopyExistingShortcut(translated: true);
                WaitFor(() => ClipboardText() == "Alt first\nAlt last",
                    "alternate Select all copies only that screen without hidden primary history");
                Require(Offset(b) == 0 && sinkA.Text.Length == 0 && sinkB.Text.Length == 0,
                    "alternate selection and copy leave peer and terminal input unchanged");
                return;

                string? ClipboardText() => clipboard.TryGetTextAsync().GetAwaiter().GetResult();
                void CopyExistingShortcut(bool translated = false)
                {
                    Require(a.IsFocused, "native menu returns Copy routing to the original terminal");
                    const RawInputModifiers copy = RawInputModifiers.Control | RawInputModifiers.Shift;
                    window.KeyPress(translated ? Key.None : Key.C, copy, PhysicalKey.C, translated ? "\u0421" : "C");
                    window.KeyRelease(translated ? Key.None : Key.C, copy, PhysicalKey.C, translated ? "\u0421" : "C");
                    Pump(75);
                }

                bool HasVisibleBufferRow(int scroll, string line) => first.ScreenBuffer.GetSnapshot(scroll).Lines.Any(row =>
                    new string(row.Select(cell => cell.Char == '\0' ? ' ' : cell.Char).ToArray()).TrimEnd(' ') == line);

                (SKColor Primary, SKColor Peer) SelectionPaint()
                {
                    using var frame = window.CaptureRenderedFrame() ?? throw new InvalidOperationException("Missing native terminal frame.");
                    using var bytes = new MemoryStream();
                    frame.Save(bytes, PngBitmapEncoderOptions.Default);
                    using var pixels = SKBitmap.Decode(bytes.ToArray()) ?? throw new InvalidOperationException("Invalid native frame.");
                    return (Sample(a), Sample(b));

                    SKColor Sample(TerminalCanvas canvas)
                    {
                        var width = (double)typeof(TerminalCanvas).GetField("_cellWidth", hidden)!.GetValue(canvas)!;
                        var height = (double)typeof(TerminalCanvas).GetField("_cellHeight", hidden)!.GetValue(canvas)!;
                        var cell = new Point(14 + 22.5 * width, 10 + height / 2);
                        var at = canvas.TranslatePoint(cell, window) ?? throw new InvalidOperationException("Detached terminal pixel.");
                        Require(ReferenceEquals(window.InputHitTest(at), canvas), "sampled selection cell is owned by its actual terminal canvas");
                        return pixels.GetPixel((int)(at.X * window.RenderScaling), (int)(at.Y * window.RenderScaling));
                    }
                }

                void SelectAll()
                {
                    window.MouseMove(point);
                    window.MouseDown(point, MouseButton.Right);
                    window.MouseUp(point, MouseButton.Right);
                    ContextMenu? menu = null;
                    WaitFor(() => (menu = window.OpenedPopups.Select(item => item.Child).OfType<ContextMenu>()
                        .SingleOrDefault(candidate => candidate.IsOpen)) is not null &&
                        ReferenceEquals(menu, a.ContextMenu), "the physical right click opens the exact terminal menu");
                    var action = menu!.Items.OfType<MenuItem>().SingleOrDefault(item => item.Name == "TerminalSelectAll");
                    Require(action is { IsEffectivelyVisible: true, IsEffectivelyEnabled: true },
                        "native terminal context select all red: the mounted terminal menu offers Select all");
                    var popup = TopLevel.GetTopLevel(action!)!;
                    var hitPoint = action!.TranslatePoint(new Point(action.Bounds.Width / 2, action.Bounds.Height / 2), popup)!.Value;
                    Require(popup.InputHitTest(hitPoint) is Visual hit && (ReferenceEquals(hit, action) || action.IsVisualAncestorOf(hit)),
                        "the real Select all item owns its pointer hit");
                    popup.MouseMove(hitPoint);
                    popup.MouseDown(hitPoint, MouseButton.Left);
                    popup.MouseUp(hitPoint, MouseButton.Left);
                    WaitFor(() => !menu.IsOpen, "the physical Select all action dismisses the real popup");
                }
            }
            if (contextBottom)
            {
                second.ScreenBuffer.FeedText(string.Join("\r\n", Enumerable.Range(0, 100).Select(i => $"peer row {i}")));
                Pump(80);
                Point HitPoint(TerminalCanvas canvas) => canvas.TranslatePoint(new Point(32, 30), window)!.Value;
                var firstPoint = HitPoint(a);
                var secondPoint = HitPoint(b);
                Require(ReferenceEquals(window.InputHitTest(firstPoint), a) && ReferenceEquals(window.InputHitTest(secondPoint), b),
                    "the two original terminal canvases independently own their physical points");
                window.MouseWheel(secondPoint, new Vector(0, 7), default);
                window.MouseWheel(firstPoint, new Vector(0, 14), default);
                Pump(90);
                var beforePeer = Offset(b);
                Require(Offset(a) == 42 && beforePeer == 21 && !HasFinalRow(Offset(a)) && HasFinalRow(0) &&
                    sinkA.Text.Length == 0 && sinkB.Text.Length == 0,
                    "actual wheel history in each inert pane is independent from the live final row");
                var menu = OpenMenuAt(firstPoint);
                var jump = BottomAction(menu);
                Require(jump is { IsEffectivelyVisible: true, IsEffectivelyEnabled: true },
                    "native terminal context bottom red: the actual history context menu offers a local jump to latest");
                var action = jump!;
                var popup = TopLevel.GetTopLevel(action)!;
                var local = action.TranslatePoint(new Point(action.Bounds.Width / 2, action.Bounds.Height / 2), popup)!.Value;
                Require(popup.InputHitTest(local) is Visual hit && (ReferenceEquals(hit, action) || action.IsVisualAncestorOf(hit)),
                    "the mounted jump to latest menu item owns the actual popup hit");
                popup.MouseMove(local);
                popup.MouseDown(local, MouseButton.Left);
                popup.MouseUp(local, MouseButton.Left);
                WaitFor(() => !menu.IsOpen && Offset(a) == 0, "physical menu click returns the original pane to the live viewport");
                Require(HasFinalRow(Offset(a)) && Offset(b) == beforePeer && sinkA.Text.Length == 0 && sinkB.Text.Length == 0,
                    "jump to latest exposes the actual final output row, leaves peer history unchanged and sends no input");
                var liveMenu = OpenMenuAt(firstPoint);
                Require(BottomAction(liveMenu) is { IsEffectivelyEnabled: false }, "the jump is disabled at the live viewport");
                liveMenu.Close();
                return;

                bool HasFinalRow(int scroll) => first.ScreenBuffer.GetSnapshot(scroll).Lines.Any(row =>
                    new string(row.Select(cell => cell.Char).ToArray()).TrimEnd() == "row 299");

                static MenuItem? BottomAction(ContextMenu menu) => menu.Items.OfType<MenuItem>()
                    .SingleOrDefault(item => item.Name == "TerminalScrollToBottom");

                ContextMenu OpenMenuAt(Point point)
                {
                    window.MouseMove(point);
                    window.MouseDown(point, MouseButton.Right);
                    window.MouseUp(point, MouseButton.Right);
                    ContextMenu? menu = null;
                    WaitFor(() => (menu = window.OpenedPopups.Select(item => item.Child).OfType<ContextMenu>()
                        .SingleOrDefault(candidate => candidate.IsOpen)) is not null &&
                        ReferenceEquals(menu, a.ContextMenu), "the right-click mounts the original pane's real context menu");
                    return menu!;
                }
            }
            KeyInput(Key.PageUp, PhysicalKey.PageUp, RawInputModifiers.Shift);
            Require(Offset(a) == page && Offset(b) == 0 && sinkA.Text.Length == 0 && sinkB.Text.Length == 0,
                "Shift+PageUp scrolls one full local page only, without sending CSI.");
            for (var i = 0; i < (history - 1) / page + 1; i++)
                KeyInput(Key.PageUp, PhysicalKey.PageUp, RawInputModifiers.Shift);
            Require(Offset(a) == history && sinkA.Text.Length == 0, "Repeated paging clamps at the oldest row.");
            KeyInput(Key.PageDown, PhysicalKey.PageDown, RawInputModifiers.Shift);
            Require(Offset(a) == history - page && sinkA.Text.Length == 0,
                "Shift+PageDown returns one full page toward the live viewport.");
            for (var i = 0; i < (history - 1) / page + 1; i++)
                KeyInput(Key.PageDown, PhysicalKey.PageDown, RawInputModifiers.Shift);
            Require(Offset(a) == 0 && sinkA.Text.Length == 0, "Repeated paging clamps at the live viewport.");
            var historyJump = RawInputModifiers.Control | RawInputModifiers.Shift;
            KeyInput(Key.Home, PhysicalKey.Home, historyJump);
            Require(Offset(a) == history && Offset(b) == 0 && sinkA.Text.Length == 0 && sinkB.Text.Length == 0,
                "native terminal history endpoint red: Ctrl+Shift+Home goes to the oldest local row without sending CSI");
            KeyInput(Key.End, PhysicalKey.End, historyJump);
            Require(Offset(a) == 0 && Offset(b) == 0 && sinkA.Text.Length == 0 && sinkB.Text.Length == 0,
                "Ctrl+Shift+End returns only the focused terminal to the live viewport");
            KeyInput(Key.PageUp, PhysicalKey.PageUp, RawInputModifiers.None);
            WaitFor(() => sinkA.Text.Length != 0, "Unmodified PageUp reaches the terminal.");
            Require(sinkA.Text == "\u001b[5~", "Unmodified PageUp preserves CSI.");
            KeyInput(Key.PageUp, PhysicalKey.PageUp, RawInputModifiers.Shift | RawInputModifiers.Control);
            WaitFor(() => sinkA.Text.Length >= 8, "An extra modifier leaves paging to the terminal.");
            Require(Offset(a) == 0 && sinkA.Text == "\u001b[5~\u001b[5~",
                "Ctrl+Shift+PageUp is not the local paging gesture and retains the pre-existing native CSI.");
            first.ScreenBuffer.FeedText("\u001b[?1049h");
            Pump(80);
            KeyInput(Key.PageDown, PhysicalKey.PageDown, RawInputModifiers.Shift);
            WaitFor(() => sinkA.Text.Length >= 12, "Alternate screen receives the existing PageDown CSI.");
            Require(Offset(a) == 0 && sinkA.Text == "\u001b[5~\u001b[5~\u001b[6~" && sinkB.Text.Length == 0,
                "Alternate screen and sibling pane remain independent.");
            KeyInput(Key.Home, PhysicalKey.Home, historyJump);
            KeyInput(Key.End, PhysicalKey.End, historyJump);
            WaitFor(() => sinkA.Text.EndsWith("\u001b[H\u001b[F", StringComparison.Ordinal),
                "Alternate screen retains both modified endpoint CSI frames.");
            Require(Offset(a) == 0 && sinkB.Text.Length == 0,
                "No local endpoint jump is applied in the alternate screen.");
            first.ScreenBuffer.FeedText("\u001b[?1049l");
            Pump(80);
            var alternateFrames = sinkA.Text;
            KeyInput(Key.Home, PhysicalKey.Home, RawInputModifiers.None);
            KeyInput(Key.End, PhysicalKey.End, RawInputModifiers.None);
            KeyInput(Key.Home, PhysicalKey.Home, historyJump | RawInputModifiers.Alt);
            WaitFor(() => sinkA.Text == alternateFrames + "\u001b[H\u001b[F\u001b[H",
                "Ordinary and extra-modified endpoint keys still reach the terminal.");
            Require(Offset(a) == 0 && sinkB.Text.Length == 0,
                "Ordinary endpoint input does not change either pane's viewport.");
            Console.WriteLine("Terminal Shift paging and endpoints: full primary pages, clamps, ordinary and extra-modifier CSI, alternate screen and sibling.");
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
