using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Input.Raw;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.VisualTree;
using LiberCode.Controls;
using LiberCode.Core.Terminal;
using LiberCode.ViewModels;
using SkiaSharp;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Frozen ghostty/core.test.ts:252 first R/X palette sequence, mapped to
    // native built-in themes only (not arbitrary palette configuration).
    internal static void NativeTerminalFrozenPalette252()
    {
        Require(OperatingSystem.IsLinux(), "Linux native inert terminal repaint fixture");
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string frozen = "\x1b[31mR\x1b[38;5;196mX\x1b[0m";
        const string hideCursor = "\x1b[?25l";
        using var target = new TerminalTab("palette252-target", "Inert indexed", "");
        using var lightReference = new TerminalTab("palette252-light", "Inert literal light", "");
        using var darkReference = new TerminalTab("palette252-dark", "Inert literal dark", "");
        var canvas = new TerminalCanvas { Session = target, Height = 120 };
        var light = new TerminalCanvas { Session = lightReference, Height = 120 };
        var dark = new TerminalCanvas { Session = darkReference, Height = 120 };
        var panel = new StackPanel { Children = { canvas, light, dark } };
        var window = new Window { Width = 360, Height = 390, Content = panel };
        var replies = 0;
        foreach (var tab in new[] { target, lightReference, darkReference })
            tab.ScreenBuffer.ResponseRequested += _ => replies++;
        window.Show(); window.Activate();
        try
        {
            WaitFor(() => window.IsActive && new[] { canvas, light, dark }.All(c =>
                c.IsEffectivelyVisible && c.Bounds.Width > 0 && c.Bounds.Height > 0),
                "three actual inert native canvases mounted with equal geometry");
            var firstTheme = window.ActualThemeVariant;
            Require(firstTheme == ThemeVariant.Light || firstTheme == ThemeVariant.Dark,
                "mounted initial native theme resolves to light or dark");
            target.ScreenBuffer.FeedText(hideCursor + frozen);
            lightReference.ScreenBuffer.FeedText(hideCursor + "\x1b[38;2;201;42;42mR\x1b[38;2;255;0;0mX\x1b[0m");
            darkReference.ScreenBuffer.FeedText(hideCursor + "\x1b[38;2;248;113;113mR\x1b[38;2;255;0;0mX\x1b[0m");
            Pump(120);

            var original = target.ScreenBuffer.GetSnapshot(0);
            var originalCells = original.Lines.Select(row => row.ToArray()).ToArray();
            var lightOriginal = lightReference.ScreenBuffer.GetSnapshot(0);
            var darkOriginal = darkReference.ScreenBuffer.GetSnapshot(0);
            var lightCells = lightOriginal.Lines.Select(row => row.ToArray()).ToArray();
            var darkCells = darkOriginal.Lines.Select(row => row.ToArray()).ToArray();
            Require(original.Lines[0][0] is { Char: 'R', Fg: 0x01000001 } &&
                original.Lines[0][1] is { Char: 'X', Fg: 0x010000c4 } &&
                lightOriginal.Lines[0][0].Fg == 0x02c92a2a && darkOriginal.Lines[0][0].Fg == 0x02f87171 &&
                lightOriginal.Lines[0][1].Fg == 0x02ff0000 && darkOriginal.Lines[0][1].Fg == 0x02ff0000 &&
                VtScreenBuffer.CaptureTextInSnapshot(original, 0, 0, 0, 1, 0).Text == "RX",
                "exact frozen indexed R/X cells and independent literal RGB reference cells");
            Require(AllOwned(), "all native buffers and attached canvases are exact and inert");
            var before = Paint(firstTheme);
            Require(before, "initial native theme indexed and explicit reference glyphs paint identically");
            Console.WriteLine("Native frozen terminal palette 252 preflight: exact indexed and literal reference cells, mounted native paint, no transport.");
            var opposite = firstTheme == ThemeVariant.Dark ? ThemeVariant.Light : ThemeVariant.Dark;
            window.RequestedThemeVariant = opposite;
            WaitFor(() => window.ActualThemeVariant == opposite &&
                new[] { canvas, light, dark }.All(c => c.ActualThemeVariant == opposite),
                "actual mounted window changes theme without replacing sessions");
            Pump(100);
            Require(AllOwned() && SameAll(), "theme change preserves exact cached cells, cursor, source and inert peers");
            Require(Paint(opposite), "same mounted indexed ANSI red repaints from native opposite theme while extended red stays literal");

            var clipboard = window.Clipboard ?? throw new InvalidOperationException("Missing headless clipboard.");
            var point = At(canvas, new Point(32, 30));
            Require(ReferenceEquals(window.InputHitTest(point), canvas), "physical focus belongs to exact target canvas");
            window.MouseMove(point); window.MouseDown(point, MouseButton.Left); window.MouseUp(point, MouseButton.Left);
            Pump(80);
            Require(canvas.IsFocused && ReferenceEquals(window.FocusManager?.GetFocusedElement(), canvas),
                "physical focus for actual local selection");
            Press(Key.A, PhysicalKey.A, "A");
            CopyExact();
            window.RequestedThemeVariant = firstTheme;
            WaitFor(() => window.ActualThemeVariant == firstTheme && canvas.ActualThemeVariant == firstTheme,
                "same terminal returns to initial native theme without reset or replacement");
            Pump(100);
            Require(canvas.IsFocused && ReferenceEquals(window.FocusManager?.GetFocusedElement(), canvas) &&
                AllOwned() && SameAll(), "theme return preserves focus and exact source cells");
            CopyExact(); // no reselection after the theme change
            var clear = At(canvas, new Point(88, 30));
            Require(ReferenceEquals(window.InputHitTest(clear), canvas), "physical clear belongs to same terminal");
            window.MouseMove(clear); window.MouseDown(clear, MouseButton.Left); window.MouseUp(clear, MouseButton.Left);
            Pump(80);
            Require(Paint(firstTheme) && SameAll() && AllOwned(), "initial palette repaints after physical selection clear without altering source");
            Console.WriteLine("Native frozen terminal palette 252 accepted: same mounted indexed repaint and fixed extended red, return theme, physical selection copy and exact inert cells.");

            void Press(Key key, PhysicalKey physical, string symbol)
            {
                const RawInputModifiers modifiers = RawInputModifiers.Control | RawInputModifiers.Shift;
                window.KeyPress(key, modifiers, physical, symbol);
                window.KeyRelease(key, modifiers, physical, symbol);
                Pump(80);
            }
            void CopyExact()
            {
                clipboard.SetTextAsync("palette252-sentinel").GetAwaiter().GetResult();
                Press(Key.C, PhysicalKey.C, "C");
                Require(clipboard.TryGetTextAsync().GetAwaiter().GetResult() == "RX" && replies == 0,
                    "physical local copy returns exact original R/X without terminal input");
            }
            bool SameAll() => Same(target, original, originalCells) &&
                Same(lightReference, lightOriginal, lightCells) && Same(darkReference, darkOriginal, darkCells);
        }
        finally { window.Close(); }

        bool AllOwned() => ReferenceEquals(canvas.Session, target) && ReferenceEquals(light.Session, lightReference) &&
            ReferenceEquals(dark.Session, darkReference) && new[] { target, lightReference, darkReference }.All(Inert) &&
            replies == 0;
        static bool Inert(TerminalTab owner) =>
            typeof(TerminalTab).GetField("_ptySession", hidden)!.GetValue(owner) is null &&
            typeof(TerminalTab).GetField("_session", hidden)!.GetValue(owner) is null;
        static bool Same(TerminalTab tab, TerminalRenderSnapshot old, TerminalCell[][] cells)
        {
            var snapshot = tab.ScreenBuffer.GetSnapshot(0);
            return snapshot.Columns == old.Columns && snapshot.Rows == old.Rows &&
                snapshot.CursorCol == old.CursorCol && snapshot.CursorRow == old.CursorRow &&
                snapshot.CursorVisible == old.CursorVisible && snapshot.ScrollbackCount == old.ScrollbackCount &&
                snapshot.Lines.Length == cells.Length &&
                snapshot.Lines.Zip(cells).All(pair => pair.First.SequenceEqual(pair.Second));
        }
        Point At(TerminalCanvas control, Point p) => control.TranslatePoint(p, window) ??
            throw new InvalidOperationException("Detached terminal canvas");
        bool Paint(ThemeVariant theme)
        {
            using var frame = window.CaptureRenderedFrame() ?? throw new InvalidOperationException("Missing native frame");
            using var bytes = new MemoryStream(); frame.Save(bytes, PngBitmapEncoderOptions.Default);
            using var pixels = SKBitmap.Decode(bytes.ToArray()) ?? throw new InvalidOperationException("Missing native pixels");
            var reference = theme == ThemeVariant.Dark ? dark : light;
            var tr = Cell(canvas, 0); var tx = Cell(canvas, 1);
            var rr = Cell(reference, 0); var rx = Cell(reference, 1);
            var blank = Cell(canvas, 3);
            Require(blank.Distinct().Count() == 1 && rr.Distinct().Count() > 1 && rx.Distinct().Count() > 1 &&
                tr.Distinct().Count() > 1 && tx.Distinct().Count() > 1,
                "visible glyph ink in actual native target and literal controls, not empty pixels");
            return tr.SequenceEqual(rr) && tx.SequenceEqual(rx);

            SKColor[] Cell(TerminalCanvas item, int column)
            {
                var width = (double)typeof(TerminalCanvas).GetField("_cellWidth", hidden)!.GetValue(item)!;
                var height = (double)typeof(TerminalCanvas).GetField("_cellHeight", hidden)!.GetValue(item)!;
                var center = At(item, new Point(14 + (column + .5) * width, 10 + height / 2));
                Require(ReferenceEquals(window.InputHitTest(center), item), "pixel owner is exact mounted canvas");
                var a = At(item, new Point(14 + column * width, 10));
                var b = At(item, new Point(14 + (column + 1) * width, 10 + height));
                var scale = window.RenderScaling;
                var x0 = (int)Math.Ceiling(a.X * scale) + 1;
                var x1 = (int)Math.Floor(b.X * scale) - 1;
                var y0 = (int)Math.Ceiling(a.Y * scale);
                var y1 = (int)Math.Floor(b.Y * scale) - 1;
                Require(x1 > x0 && y1 > y0 && x0 >= 0 && y0 >= 0 && x1 < pixels.Width && y1 < pixels.Height,
                    "native sampled cell region is bounded");
                var colors = new List<SKColor>();
                for (var y = y0; y <= y1; y++)
                    for (var x = x0; x <= x1; x++) colors.Add(pixels.GetPixel(x, y));
                return colors.ToArray();
            }
        }
    }
}
