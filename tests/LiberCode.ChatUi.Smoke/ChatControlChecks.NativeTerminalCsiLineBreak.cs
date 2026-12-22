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
    // Frozen packages/contracts/src/terminal.test.ts:13: keep line breaks a
    // terminal executed within split CSI. This witnesses painted semantics,
    // not an equality claim about the separate web transport-history bytes.
    internal static void NativeTerminalCsiLineBreak()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string first = "ROW";
        const string next = "READY";
        using var inert = new TerminalTab("csi-raw-lines", "Offline CSI display fixture", "");
        var canvas = new TerminalCanvas { Session = inert };
        var window = new Window { Width = 745, Height = 350, Content = canvas };
        try
        {
            window.Show(); window.Activate();
            WaitFor(() => window.IsActive && canvas.IsEffectivelyVisible && canvas.Bounds.Width > 100 &&
                ReferenceEquals(canvas.Session, inert), "the real native terminal renderer owns one mounted offline screen");
            var screen = inert.ScreenBuffer;
            var clipboard = window.Clipboard ?? throw new InvalidOperationException("Missing isolated headless clipboard.");
            var host = typeof(TerminalTab);
            bool TransportAbsent() => host.GetField("_ptySession", hidden)!.GetValue(inert) is null &&
                host.GetField("_session", hidden)!.GetValue(inert) is null;
            Require(TransportAbsent(), "the mounted display fixture never starts a PTY or a shell");
            screen.FeedText(first);
            screen.FeedText("\u001b[3");
            Pump(100);
            var split = screen.GetSnapshot(0);
            using var prefixFrame = window.CaptureRenderedFrame() ?? throw new InvalidOperationException("Missing rendered terminal frame.");
            Require(split.CursorRow == 0 && split.CursorCol == 3 && Line(split, 0) == first && Line(split, 1) == "" &&
                OwnsPointerCell(0, 0) && TransportAbsent(),
                "the real painted canvas has ROW at col0 and no literal bytes while the split CSI is pending");
            Console.WriteLine("Native terminal CSI line-break preflight: mounted inert ROW and pending split ESC[3 with no literal control bytes.");

            screen.FeedText("\r\n1mREADY");
            Pump(100);
            var completed = screen.GetSnapshot(0);
            Require(ExactFrame(completed, first, next),
                "W1211 red: CRLF within a completed split CSI must preserve ROW and put READY at next-row column zero without printing CSI bytes");
            Require(PaintAndPhysicalCopy() == "ROW\nREADY",
                "native mouse drag and Copy confirm the exact painted ROW and READY text from separate terminal lines");

            Clear();
            screen.FeedText(first);
            screen.FeedText("\u001b[3");
            screen.FeedText("\r\n1\u001b[mREADY");
            Pump(100);
            Require(ExactFrame(screen.GetSnapshot(0), first, next) && PaintAndPhysicalCopy() == "ROW\nREADY",
                "a fresh replacement CSI immediately after CRLF does not swallow the new row or print the interrupted parameters");

            Clear();
            screen.FeedText(first);
            screen.FeedText("\u001b[" + new string('3', 260));
            screen.FeedText("\r\nmREADY");
            Pump(100);
            Require(ExactFrame(screen.GetSnapshot(0), first, next) && PaintAndPhysicalCopy() == "ROW\nREADY" &&
                TransportAbsent(), "overflow-ignore CSI still executes CR/LF, drops the malformed payload, and never launches a shell");
            Console.WriteLine("Native terminal CSI line-break accepted: split, replacement, and oversized CSI preserve exact painted and physically copied line breaks.");

            static bool ExactFrame(TerminalRenderSnapshot frame, string top, string bottom) =>
                frame is { CursorRow: 1, CursorCol: 5, ScrollbackCount: 0 } &&
                Line(frame, 0) == top && Line(frame, 1) == bottom && frame.Lines.Skip(2).All(row =>
                    row.All(cell => cell.Char is ' ' or '\0'));
            static string Line(TerminalRenderSnapshot frame, int row) =>
                new string(frame.Lines[row].Select(cell => cell.Char == '\0' ? ' ' : cell.Char).ToArray()).TrimEnd(' ');

            void Clear()
            {
                screen.FeedText("\u001b[0m\u001b[2J\u001b[H");
                Pump(100);
                var blank = screen.GetSnapshot(0);
                Require(blank.CursorRow == 0 && blank.CursorCol == 0 && Line(blank, 0) == "" && Line(blank, 1) == "",
                    "real VT clear/home isolates each split vector on the same canvas");
            }

            bool OwnsPointerCell(int row, int col) => window.InputHitTest(Cell(row, col)) is Visual hit &&
                (ReferenceEquals(hit, canvas) || canvas.IsVisualAncestorOf(hit));

            string? PaintAndPhysicalCopy()
            {
                using var frame = window.CaptureRenderedFrame() ?? throw new InvalidOperationException("Missing live native terminal frame.");
                clipboard.SetTextAsync("untouched terminal clipboard sentinel").GetAwaiter().GetResult();
                // Isolate consecutive physical gestures from default double-click word mode.
                Pump(520);
                var start = Cell(0, 0);
                var end = Cell(1, next.Length - 1);
                Require(OwnsPointerCell(0, 0) && OwnsPointerCell(1, next.Length - 1),
                    "both real terminal paint coordinates belong to the mounted canvas");
                window.MouseMove(start);
                window.MouseDown(start, MouseButton.Left, RawInputModifiers.None);
                window.MouseMove(end, RawInputModifiers.LeftMouseButton);
                window.MouseUp(end, MouseButton.Left, RawInputModifiers.None);
                Require(canvas.IsFocused, "physical multi-row selection is routed to the real terminal canvas");
                var copy = OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control | RawInputModifiers.Shift;
                window.KeyPress(Key.C, copy, PhysicalKey.C, null);
                window.KeyRelease(Key.C, copy, PhysicalKey.C, null);
                Pump(90);
                return clipboard.TryGetTextAsync().GetAwaiter().GetResult();
            }

            Point Cell(int row, int col)
            {
                var width = (double)typeof(TerminalCanvas).GetField("_cellWidth", hidden)!.GetValue(canvas)!;
                var height = (double)typeof(TerminalCanvas).GetField("_cellHeight", hidden)!.GetValue(canvas)!;
                return canvas.TranslatePoint(new Point(14 + (col + .5) * width, 10 + (row + .5) * height), window)
                    ?? throw new InvalidOperationException("Detached terminal fixture.");
            }
        }
        finally { window.Close(); }
    }
}
