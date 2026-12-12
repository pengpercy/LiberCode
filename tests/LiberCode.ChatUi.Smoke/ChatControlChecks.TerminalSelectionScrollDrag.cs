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
    internal static void TerminalSelectionScrollDrag()
    {
        using var tab = new TerminalTab("drag-fixture", "Inert alternate-screen output", "");
        var canvas = new TerminalCanvas { Session = tab };
        var window = new Window { Width = 745, Height = 350, Content = canvas };
        window.Show();
        try
        {
            Pump(100);
            var rows = tab.ScreenBuffer.GetSnapshot(0).Rows;
            var pointerRow = rows - 4;
            string Row(int index) => $"row {index:D3}";
            tab.ScreenBuffer.FeedText("\x1b[?1049h\x1b[H" + string.Join("\r\n", Enumerable.Range(0, rows).Select(Row)));
            Pump(70);
            Require(VisibleText(pointerRow) == Row(pointerRow), "the actual terminal pointer covers the seeded alternate screen text");
            var left = Cell(pointerRow, 0);
            var right = Cell(pointerRow, Row(pointerRow).Length - 1);
            window.MouseDown(left, MouseButton.Left, RawInputModifiers.None);
            window.MouseMove(right, RawInputModifiers.LeftMouseButton);
            Require(canvas.IsFocused, "a real mouse press focused the terminal selection owner");
            Copy();
            Require(Read() == Row(pointerRow), "the ongoing mouse drag first copies exactly one real terminal row");

            tab.ScreenBuffer.FeedText("\r\n" + Row(rows) + "\r\n" + Row(rows + 1));
            Pump(55);
            Require(VisibleText(pointerRow - 2) == Row(pointerRow) && VisibleText(pointerRow) == Row(pointerRow + 2) &&
                tab.ScreenBuffer.GetSnapshot(0).ScrollbackCount == 0, "two alternate-screen scrolls moved the starting text without growing primary scrollback");
            var last = Cell(pointerRow, Row(pointerRow).Length);
            window.MouseMove(last, RawInputModifiers.LeftMouseButton);
            window.MouseUp(last, MouseButton.Left, RawInputModifiers.None);
            tab.ScreenBuffer.FeedText("\r\n" + Row(rows + 2));
            Pump(65);
            Copy();
            Require(Read() == string.Join("\n", Enumerable.Range(pointerRow, 3).Select(Row)),
                "the real terminal drag remains anchored to its text as output scrolls under the pointer");

            var previous = Read();
            window.MouseDown(Cell(0, 0), MouseButton.Left, RawInputModifiers.None);
            window.MouseMove(Cell(0, 5), RawInputModifiers.LeftMouseButton);
            tab.ScreenBuffer.FeedText("\r\n" + Row(rows + 3) + "\r\n" + Row(rows + 4));
            Pump(65);
            window.MouseMove(Cell(0, 6), RawInputModifiers.LeftMouseButton);
            window.MouseUp(Cell(0, 6), MouseButton.Left, RawInputModifiers.None);
            Copy();
            Require(Read() == previous, "the loss of the original alternate-screen row must not copy a replacement row");

            string VisibleText(int row) => new string(tab.ScreenBuffer.GetSnapshot(0).Lines[row].Select(cell => cell.Char).ToArray()).TrimEnd();
            string? Read()
            {
                var read = window.Clipboard!.TryGetTextAsync();
                for (var i = 0; i < 90 && !read.IsCompleted; i++) Pump(10);
                Require(read.IsCompletedSuccessfully, "the real clipboard read finished");
                return read.GetAwaiter().GetResult();
            }

            void Copy()
            {
                var keys = OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control | RawInputModifiers.Shift;
                window.KeyPress(Key.C, keys, PhysicalKey.C, null);
                window.KeyRelease(Key.C, keys, PhysicalKey.C, null);
                Pump(70);
            }

            Point Cell(int row, int col)
            {
                const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
                var width = (double)typeof(TerminalCanvas).GetField("_cellWidth", flags)!.GetValue(canvas)!;
                var height = (double)typeof(TerminalCanvas).GetField("_cellHeight", flags)!.GetValue(canvas)!;
                var local = new Point(14 + (col + 0.5) * width, 10 + (row + 0.5) * height);
                return canvas.TranslatePoint(local, window) ?? throw new InvalidOperationException("Terminal canvas is not mounted.");
            }
        }
        finally { window.Close(); }
    }
}
