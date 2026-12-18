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
    // Frozen ghostty/surface.test.ts:306: Linux empty copy chords and SIGINT;
    // positive selected Ctrl+Insert uses the same real native input path.
    internal static void NativeTerminalInsertCopyRouting()
    {
        Require(OperatingSystem.IsLinux(), "the frozen Linux terminal shortcut profile is required");
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const RawInputModifiers ctrl = RawInputModifiers.Control;
        const string literal = "SELECTED_OUTPUT", sentinel = "clipboard unchanged";
        const string interrupt = "\u0003", modifiedInsert = "\u001b[2;7~";
        using var tab = new TerminalTab("insert-copy", "Terminal", "");
        using var sink = new FaultingFrameSink();
        // Existing controlled plan constructor plus an in-memory transport:
        // neither SSH, shell, subprocess nor network is started by this test.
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
            clipboard.SetTextAsync(sentinel).GetAwaiter().GetResult();
            tab.ScreenBuffer.FeedText(literal);
            Pump(90);
            var width = (double)typeof(TerminalCanvas).GetField("_cellWidth", hidden)!.GetValue(canvas)!;
            var height = (double)typeof(TerminalCanvas).GetField("_cellHeight", hidden)!.GetValue(canvas)!;
            var completed = typeof(TerminalCanvas).GetField("_completedSelectionText", hidden)!;
            Point Cell(int column) => canvas.TranslatePoint(new Point(14 + (column + .5) * width, 10 + height / 2), window)!.Value;
            var initial = Cell(0);
            window.MouseMove(initial);
            window.MouseDown(initial, MouseButton.Left);
            window.MouseUp(initial, MouseButton.Left);
            Pump(60);
            Require(width > 0 && height > 0 && canvas.IsFocused && completed.GetValue(canvas) is null &&
                Read() == sentinel && sink.Text.Length == 0,
                "the mounted terminal owns real keyboard focus with no selection and a silent synthetic sink");
            Console.WriteLine("Native Insert copy preflight: real terminal focus without a selection, sentinel clipboard, in-memory sink.");

            Press(Key.C, ctrl | RawInputModifiers.Shift, PhysicalKey.C, "C");
            Require(Read() == sentinel && sink.Text.Length == 0 && completed.GetValue(canvas) is null,
                "empty Ctrl+Shift+C writes neither clipboard nor terminal input");
            Press(Key.Insert, ctrl, PhysicalKey.Insert, null);
            Require(Read() == sentinel && sink.Text.Length == 0 && completed.GetValue(canvas) is null,
                "empty Ctrl+Insert writes neither clipboard nor terminal input");
            Press(Key.C, ctrl, PhysicalKey.C, "c");
            WaitFor(() => sink.Text.Length >= interrupt.Length, "plain Ctrl+C reaches the captured terminal input");
            Require(Read() == sentinel && sink.Text == interrupt && completed.GetValue(canvas) is null,
                "plain Ctrl+C with no selection sends exactly SIGINT");
            Press(Key.Insert, ctrl | RawInputModifiers.Alt, PhysicalKey.Insert, null);
            for (var i = 0; i < 60 && sink.Text.Length < interrupt.Length + modifiedInsert.Length; i++) Pump(20);
            Require(Read() == sentinel && sink.Text == interrupt + modifiedInsert && completed.GetValue(canvas) is null,
                "non-copy Ctrl+Alt+Insert sends the exact modified Insert sequence after SIGINT");

            // Existing native physical-C smoke uses the same measured glyph
            // cell drag. Wait beyond multiclick timing before a second press.
            Pump(600);
            window.MouseMove(initial);
            window.MouseDown(initial, MouseButton.Left);
            window.MouseMove(Cell(literal.Length - 1), RawInputModifiers.LeftMouseButton);
            window.MouseUp(Cell(literal.Length - 1), MouseButton.Left);
            Pump(60);
            Require(completed.GetValue(canvas) as string == literal && Read() == sentinel,
                "a real drag selects the positive Ctrl+Insert payload without writing");
            Press(Key.Insert, ctrl, PhysicalKey.Insert, null);
            Require(Read() == literal && sink.Text == interrupt + modifiedInsert,
                "selected Ctrl+Insert copies the literal and sends no terminal input");
            Console.WriteLine("Native Insert copy: silent empty copy chords, SIGINT, exact modified Insert and selected Ctrl+Insert.");

            string? Read() => clipboard.TryGetTextAsync().GetAwaiter().GetResult();
            void Press(Key key, RawInputModifiers modifiers, PhysicalKey physical, string? symbol)
            {
                window.KeyPress(key, modifiers, physical, symbol);
                window.KeyRelease(key, modifiers, physical, symbol);
                Pump(65);
            }
        }
        finally { window.Close(); }
    }
}
