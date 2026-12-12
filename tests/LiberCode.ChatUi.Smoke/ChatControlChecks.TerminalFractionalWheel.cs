using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Input.Raw;
using LiberCode.Controls;
using LiberCode.ViewModels;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void TerminalFractionalWheel()
    {
        using var first = new TerminalTab("wheel-first", "Inert terminal wheel fixture", "");
        using var second = new TerminalTab("wheel-second", "Independent inert terminal fixture", "");
        var canvas = new TerminalCanvas { Session = first };
        var window = new Window { Width = 745, Height = 350, Content = canvas };
        window.Show();
        try
        {
            Pump(100);
            Seed(first, "first");
            var left = Cell(0);
            var right = Cell("first-000".Length - 1);
            var point = Cell(12);
            // Actual Avalonia wheel delta is measured in detents; TerminalCanvas
            // maps one detent to three rows. Send 5/16 row per raw event.
            const double fractional = 5d / 16 / 3;
            RowIs("first-012", "the actual terminal initially shows live output");
            for (var i = 0; i < 3; i++) Wheel(fractional);
            RowIs("first-012", "three sub-row events do not scroll early");
            Wheel(fractional);
            RowIs("first-011", "the fourth fractional terminal wheel event reveals exactly one history row");
            for (var i = 0; i < 3; i++) Wheel(fractional);
            RowIs("first-010", "the fractional remainder survives crossing a full row");
            Wheel(1);
            RowIs("first-007", "one discrete wheel detent still reveals three history rows");
            Wheel(-1);
            RowIs("first-010", "one opposite discrete wheel detent scrolls three rows toward live output");

            Wheel(fractional); // Previous remainder now totals one half-row.
            canvas.Session = second;
            Pump(65);
            Seed(second, "other");
            for (var i = 0; i < 3; i++) Wheel(fractional);
            RowIs("other-012", "a terminal rebind does not inherit the previous terminal's fractional remainder");
            Wheel(fractional);
            RowIs("other-011", "the new terminal owns its own independent fractional sequence");

            Wheel(0.5 / 3); // The outstanding +0.25 rows are now +0.75.
            Wheel(-1.25 / 3);
            RowIs("other-011", "an opposite fractional event with a net minus half row does not move");
            Wheel(-0.625 / 3);
            RowIs("other-012", "the retained opposite fraction crosses one row on the next event");

            void Wheel(double delta) => window.MouseWheel(point, new Vector(0, delta), default);

            void RowIs(string expected, string description)
            {
                var clear = window.Clipboard!.SetTextAsync("wheel fixture: no row captured yet");
                for (var i = 0; i < 90 && !clear.IsCompleted; i++) Pump(10);
                Require(clear.IsCompletedSuccessfully, "the real clipboard was cleared before sampling the row");
                window.MouseDown(left, MouseButton.Left, RawInputModifiers.None);
                window.MouseMove(right, RawInputModifiers.LeftMouseButton);
                window.MouseUp(right, MouseButton.Left, RawInputModifiers.None);
                var keys = OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control | RawInputModifiers.Shift;
                window.KeyPress(Key.C, keys, PhysicalKey.C, null);
                window.KeyRelease(Key.C, keys, PhysicalKey.C, null);
                Pump(45);
                var read = window.Clipboard!.TryGetTextAsync();
                for (var i = 0; i < 90 && !read.IsCompleted; i++) Pump(10);
                Require(read.IsCompletedSuccessfully, "the actual terminal clipboard read finished");
                var actual = read.GetAwaiter().GetResult();
                Require(actual == expected, $"{description}: expected {expected}, saw {actual}");
            }

            Point Cell(int col)
            {
                const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
                var width = (double)typeof(TerminalCanvas).GetField("_cellWidth", flags)!.GetValue(canvas)!;
                var height = (double)typeof(TerminalCanvas).GetField("_cellHeight", flags)!.GetValue(canvas)!;
                var local = new Point(14 + (col + 0.5) * width, 10 + 0.5 * height);
                return canvas.TranslatePoint(local, window) ?? throw new InvalidOperationException("Terminal canvas is not mounted.");
            }
        }
        finally { window.Close(); }

        static void Seed(TerminalTab tab, string prefix)
        {
            var rows = tab.ScreenBuffer.GetSnapshot(0).Rows;
            tab.ScreenBuffer.FeedText("\x1b[H" + string.Join("\r\n",
                Enumerable.Range(0, rows + 12).Select(index => $"{prefix}-{index:D3}")));
            Pump(55);
            Require(tab.ScreenBuffer.GetSnapshot(0).ScrollbackCount == 12, "the terminal fixture has exactly twelve rows of real scrollback");
        }
    }
}
