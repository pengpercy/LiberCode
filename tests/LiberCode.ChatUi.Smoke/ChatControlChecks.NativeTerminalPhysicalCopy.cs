using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Input.Raw;
using LiberCode.Controls;
using LiberCode.Core.Terminal;
using LiberCode.ViewModels;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Frozen ghostty/surface.test.ts:291, Cyrillic Es on the physical C key.
    internal static void NativeTerminalPhysicalCopy(bool combining = false)
    {
        if (OperatingSystem.IsMacOS()) return;
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string text = "SELECTED_OUTPUT", sentinel = "unchanged", es = "\u0421";
        const RawInputModifiers copy = RawInputModifiers.Control | RawInputModifiers.Shift;
        using var tab = new TerminalTab("copy", "Output", "");
        using var sink = new FaultingFrameSink();
        // Only an injected in-memory sink, never a shell or network connection.
        var plan = ControlledSshPtyPlan.Prepare(Environment.ProcessPath!, AppContext.BaseDirectory,
            "offline-fixture", "/fixture", registered: true)!;
        var ctor = typeof(InteractivePtySession).GetConstructor(hidden, null,
            [typeof(string), typeof(ControlledSshPtyPlan), typeof(ITerminalPtyTransport), typeof(byte[]), typeof(VtScreenBuffer)], null)!;
        using var session = (InteractivePtySession)ctor.Invoke([tab.Id, plan, sink, Array.Empty<byte>(), tab.ScreenBuffer]);
        typeof(TerminalTab).GetField("_ptySession", hidden)!.SetValue(tab, Task.FromResult(session));
        var canvas = new TerminalCanvas { Session = tab };
        var window = new Window { Width = 660, Height = 280, Content = canvas };
        window.Show();
        try
        {
            Pump(140);
            var clipboard = window.Clipboard ?? throw new InvalidOperationException("Missing headless clipboard.");
            if (combining)
            {
                tab.ScreenBuffer.FeedText("\u001b[1;3;4;38;2;123;45;67me");
                tab.ScreenBuffer.FeedText(new string('\u0301', 32));
                tab.ScreenBuffer.FeedText(new string('\u0301', 32));
                tab.ScreenBuffer.FeedText("\u001b[0m 界");
            }
            else
                tab.ScreenBuffer.FeedText(text);
            Pump(90);
            var width = (double)typeof(TerminalCanvas).GetField("_cellWidth", hidden)!.GetValue(canvas)!;
            var height = (double)typeof(TerminalCanvas).GetField("_cellHeight", hidden)!.GetValue(canvas)!;
            Point Cell(int column) => canvas.TranslatePoint(new Point(14 + (column + .5) * width, 10 + height / 2), window)!.Value;
            if (combining)
            {
                var frame = tab.ScreenBuffer.GetSnapshot(0);
                Require(frame.Lines[0][0].Char == 'e' &&
                    frame.Lines[0][0].Flags.HasFlag(TerminalCellFlags.Bold | TerminalCellFlags.Italic | TerminalCellFlags.Underline),
                    "the exact styled base cell was provided by offline terminal output");
                Require(frame.Lines[0][1].Char == ' ' && frame.Lines[0][2].Char == '界' &&
                    frame.Lines[0][3].Flags.HasFlag(TerminalCellFlags.WideContinuation) && frame.CursorCol == 4,
                    "native terminal combining cell red: split combining marks do not consume screen columns");
                window.MouseMove(Cell(0));
                for (var click = 0; click < 2; click++)
                {
                    window.MouseDown(Cell(0), MouseButton.Left);
                    window.MouseUp(Cell(0), MouseButton.Left);
                }
                Pump(65);
                clipboard.SetTextAsync(sentinel).GetAwaiter().GetResult();
                Press(Key.C, copy, PhysicalKey.C, "C");
                Require(canvas.IsFocused && Read() == "e" + new string('\u0301', 64) && sink.Text == "",
                    "one selected styled cell copies the complete grapheme, without the adjacent wide cell or input");
                return;
            }
            window.MouseDown(Cell(0), MouseButton.Left);
            window.MouseMove(Cell(text.Length - 1), RawInputModifiers.LeftMouseButton);
            window.MouseUp(Cell(text.Length - 1), MouseButton.Left);
            Pump(60);
            Press(Key.C, copy, PhysicalKey.C, "C");
            Require(canvas.IsFocused && Read() == text && sink.Text == "", "the native drag selection copies on logical C");
            clipboard.SetTextAsync(sentinel).GetAwaiter().GetResult();
            Press(Key.None, copy, PhysicalKey.X, es);
            Press(Key.None, copy | RawInputModifiers.Alt, PhysicalKey.C, es);
            Press(Key.None, copy, PhysicalKey.C, "X");
            Press(Key.ImeProcessed, copy, PhysicalKey.C, es);
            Require(Read() == sentinel && sink.Text == "", "unrelated physical keys, AltGr Latin remaps and IME input are not copy");
            Press(Key.None, copy, PhysicalKey.C, es);
            Require(Read() == text && sink.Text == "", "physical C with Cyrillic Es must copy the selected output without terminal input");

            clipboard.SetTextAsync(sentinel).GetAwaiter().GetResult();
            Press(Key.C, RawInputModifiers.Control, PhysicalKey.C, "c");
            WaitFor(() => sink.Text == "\u0003", "plain Ctrl+C still interrupts the original in-memory target");
            Press(Key.None, copy, PhysicalKey.C, es);
            Require(Read() == sentinel && sink.Text == "\u0003", "no selection must leave both the clipboard and input unchanged");

            string? Read() => clipboard.TryGetTextAsync().GetAwaiter().GetResult();
            void Press(Key key, RawInputModifiers modifiers, PhysicalKey physical, string symbol)
            {
                window.KeyPress(key, modifiers, physical, symbol);
                window.KeyRelease(key, modifiers, physical, symbol);
                Pump(65);
            }
        }
        finally { window.Close(); }
    }
}
