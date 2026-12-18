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
    // Frozen ghostty/surface.test.ts:417: same selected text survives a spinner
    // redraw; changed selected text clears both selection content and position.
    internal static void NativeTerminalSelectionRedraw()
    {
        const string original = "* Working |";
        const string changed = "* Working /";
        const string sentinel = "fresh clipboard sentinel after changed VT redraw";
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        using var tab = new TerminalTab("selection-redraw", "Inert spinner fixture", "");
        var canvas = new TerminalCanvas { Session = tab };
        var window = new Window { Width = 745, Height = 350, Content = canvas };
        window.Show();
        window.Activate();
        try
        {
            Pump(100);
            tab.ScreenBuffer.FeedText(original);
            Pump(70);
            Require(ExactRowPrefix(original) && ReferenceEquals(canvas.Session, tab),
                "the actual mounted terminal shows exactly the frozen original spinner row");
            var left = Cell(0);
            var right = Cell(original.Length - 1);
            window.MouseMove(left);
            window.MouseDown(left, MouseButton.Left, RawInputModifiers.None);
            window.MouseMove(right, RawInputModifiers.LeftMouseButton);
            window.MouseUp(right, MouseButton.Left, RawInputModifiers.None);
            Require(canvas.IsFocused && Anchored(), "a real finished pointer drag owns a terminal selection");
            var clipboard = window.Clipboard ?? throw new InvalidOperationException("Missing native test clipboard.");
            Write("initial clipboard sentinel");
            Copy();
            Require(Read() == original, "the actual native Copy writes the exact selected text, including the spinner");

            tab.ScreenBuffer.FeedText("\r\x1b[2K" + original);
            Pump(75);
            Require(ExactRowPrefix(original) && Anchored(),
                "the same-text in-place redraw leaves the selected real row and both anchors");
            Write("fresh clipboard sentinel after unchanged VT redraw");
            Copy();
            Require(Read() == original, "the identical rewrite leaves the same selection copyable");

            tab.ScreenBuffer.FeedText("\r\x1b[2K" + changed);
            Pump(75);
            Require(ExactRowPrefix(changed) && canvas.IsFocused && ReferenceEquals(canvas.Session, tab),
                "a real VT erase-and-rewrite changed only the selected final spinner cell under the same owner");
            Write(sentinel);
            Require(Read() == sentinel, "the fresh clipboard sentinel was actually written before Copy");
            Console.WriteLine("Native terminal selection redraw preflight: mounted mouse drag copied '* Working |'; identical VT redraw retained it; exact changed spinner '* Working /' is rendered.");
            using var changedFrame = window.CaptureRenderedFrame()
                ?? throw new InvalidOperationException("Missing live native terminal redraw frame.");
            var clearedDuringPaint = !Anchored();
            Copy();
            var copiedAfterChange = Read();
            Require(copiedAfterChange == sentinel,
                $"Native terminal selection redraw semantic gap: Copy after selected text changes must preserve the fresh clipboard sentinel; actual: '{copiedAfterChange}'.");
            Require(clearedDuringPaint && !Anchored(),
                "the changed selection has no mouse anchor from the native paint, before Copy");
            Console.WriteLine("Native terminal selection redraw accepted: unchanged redraw retained the selection; changed redraw cleared both anchors and preserved the fresh clipboard sentinel.");

            bool ExactRowPrefix(string expected)
            {
                var cells = tab.ScreenBuffer.GetSnapshot(0).Lines[0];
                return cells.Length > expected.Length &&
                    new string(cells.Take(expected.Length).Select(cell => cell.Char).ToArray()) == expected &&
                    cells[expected.Length].Char == ' ';
            }

            void Write(string text)
            {
                var write = clipboard.SetTextAsync(text);
                for (var i = 0; i < 100 && !write.IsCompleted; i++) Pump(10);
                Require(write.IsCompletedSuccessfully, "the real clipboard write finished");
                write.GetAwaiter().GetResult();
            }

            string? Read()
            {
                var read = clipboard.TryGetTextAsync();
                for (var i = 0; i < 100 && !read.IsCompleted; i++) Pump(10);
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

            Point Cell(int col)
            {
                var width = (double)typeof(TerminalCanvas).GetField("_cellWidth", hidden)!.GetValue(canvas)!;
                var height = (double)typeof(TerminalCanvas).GetField("_cellHeight", hidden)!.GetValue(canvas)!;
                var local = new Point(14 + (col + 0.5) * width, 10 + 0.5 * height);
                return canvas.TranslatePoint(local, window) ?? throw new InvalidOperationException("Terminal canvas is not mounted.");
            }
        }
        finally { window.Close(); }

        bool Anchored() => typeof(TerminalCanvas).GetField("_selStart", hidden)!.GetValue(canvas) is not null ||
            typeof(TerminalCanvas).GetField("_selEnd", hidden)!.GetValue(canvas) is not null;
    }
}
