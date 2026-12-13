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
    internal static void NativeTerminalPhysicalCopy()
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
            tab.ScreenBuffer.FeedText(text);
            Pump(90);
            var width = (double)typeof(TerminalCanvas).GetField("_cellWidth", hidden)!.GetValue(canvas)!;
            var height = (double)typeof(TerminalCanvas).GetField("_cellHeight", hidden)!.GetValue(canvas)!;
            Point Cell(int column) => canvas.TranslatePoint(new Point(14 + (column + .5) * width, 10 + height / 2), window)!.Value;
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
