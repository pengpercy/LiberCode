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
    // The final exact explicit-RGB faint+inverse vector from frozen
    // Ghostty core.test.ts:189. Both native canvases are output-only inert
    // fixtures; the peer receives an independent literal resolved color.
    internal static void NativeTerminalFrozenFaintInverse189()
    {
        Require(OperatingSystem.IsLinux(), "Linux Headless native terminal paint fixture only");
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const TerminalCellFlags dimInverse = TerminalCellFlags.Dim | TerminalCellFlags.Inverse;
        const string sentinel = "untouched faint inverse native clipboard";
        const string expectedText = "C\nR\n█";
        const string target = "\u001b[2;7;38;2;40;100;200;48;2;12;34;56mC\u001b[0m";
        const string literal = "\u001b[38;2;22;59;112;48;2;40;100;200mC\u001b[0m";
        const string inverse = "\u001b[7;38;2;40;100;200;48;2;12;34;56mR\u001b[0m";
        const string inverseLiteral = "\u001b[38;2;12;34;56;48;2;40;100;200mR\u001b[0m";
        const string block = "\u001b[38;2;22;59;112;48;2;40;100;200m█\u001b[0m";
        var expectedForeground = new SKColor(22, 59, 112);
        var expectedBackground = new SKColor(40, 100, 200);
        using var first = new TerminalTab("frozen-faint-inverse-189", "Inert faint inverse", "");
        using var reference = new TerminalTab("frozen-faint-reference-189", "Independent literal RGB", "");
        var a = new TerminalCanvas { Session = first };
        var b = new TerminalCanvas { Session = reference };
        var panes = new Grid { RowDefinitions = new RowDefinitions("180,180"), Children = { a, b } };
        Grid.SetRow(b, 1);
        var window = new Window { Width = 660, Height = 430, Content = panes };
        var replies = 0;
        var titles = 0;
        first.ScreenBuffer.ResponseRequested += _ => replies++;
        reference.ScreenBuffer.ResponseRequested += _ => replies++;
        first.ScreenBuffer.TitleChanged += _ => titles++;
        reference.ScreenBuffer.TitleChanged += _ => titles++;
        window.Show(); window.Activate();
        try
        {
            WaitFor(() => Owns() && a.Bounds.Width > 0 && a.Bounds.Size == b.Bounds.Size &&
                first.ScreenBuffer.GetSnapshot(0).Columns >= 5 && first.ScreenBuffer.GetSnapshot(0).Rows >= 4 &&
                first.ScreenBuffer.GetSnapshot(0).Columns == reference.ScreenBuffer.GetSnapshot(0).Columns &&
                first.ScreenBuffer.GetSnapshot(0).Rows == reference.ScreenBuffer.GetSnapshot(0).Rows,
                "two equally arranged actual mounted native terminal canvas owners");
            // A common hidden cursor isolates glyphs. The frozen C vector
            // itself, including reset, is exactly unchanged.
            first.ScreenBuffer.FeedText("\u001b[?25l" + target + "\r\n" + inverse + "\r\n" + block);
            reference.ScreenBuffer.FeedText("\u001b[?25l" + literal + "\r\n" + inverseLiteral + "\r\n" + block);
            Pump(100);
            var native = first.ScreenBuffer.GetSnapshot(0);
            var direct = reference.ScreenBuffer.GetSnapshot(0);
            Require(native.Lines[0][0] is { Char: 'C', Fg: 0x022864c8, Bg: 0x020c2238,
                    Flags: dimInverse } &&
                direct.Lines[0][0] is { Char: 'C', Fg: 0x02163b70, Bg: 0x022864c8, Flags: TerminalCellFlags.None } &&
                native.Lines[1][0] is { Char: 'R', Fg: 0x022864c8, Bg: 0x020c2238, Flags: TerminalCellFlags.Inverse } &&
                direct.Lines[1][0] is { Char: 'R', Fg: 0x020c2238, Bg: 0x022864c8, Flags: TerminalCellFlags.None } &&
                native.Lines[2][0] == direct.Lines[2][0] && native.Lines[2][0].Char == '█' &&
                native.CursorCol == direct.CursorCol && native.CursorRow == direct.CursorRow &&
                !native.CursorVisible && !direct.CursorVisible && native.ScrollbackCount == 0 && direct.ScrollbackCount == 0 &&
                first.ScreenBuffer.CaptureRetainedSelection()?.Text == expectedText &&
                reference.ScreenBuffer.CaptureRetainedSelection()?.Text == expectedText && Owns(),
                "independent exact frozen raw C colors and faint/inverse flags, literal RGB reference, ordinary inverse control and retained original text");

            var plainA = Paint(a);
            var plainB = Paint(b);
            Require(plainA.Length == 3 && plainB.Length == 3 &&
                plainA.Zip(plainB).All(pair => pair.First.Length == pair.Second.Length && pair.First.Length > 0) &&
                plainA[0].Contains(expectedBackground) && plainB[0].Contains(expectedBackground) &&
                plainA[0].Distinct().Count() > 1 && plainB[0].Distinct().Count() > 1 &&
                plainA[1].SequenceEqual(plainB[1]) && plainA[1].Distinct().Count() > 1 &&
                plainA[2].SequenceEqual(plainB[2]) && plainB[2].Contains(expectedForeground),
                "independent actual native inverse-without-dim and opaque literal block controls agree, exact frozen C background and glyph ink are visible");

            var clipboard = window.Clipboard ?? throw new InvalidOperationException("Missing native clipboard.");
            SelectAndCopy(a, first);
            var selectedA = Paint(a);
            Focus(b);
            clipboard.SetTextAsync(sentinel).GetAwaiter().GetResult();
            KeyInput(Key.C, PhysicalKey.C);
            Require(clipboard.TryGetTextAsync().GetAwaiter().GetResult() == sentinel,
                "fresh physical peer focus cannot copy the first native canvas selection");
            SelectAndCopy(b, reference);
            var selectedB = Paint(b);
            Require(selectedA.Zip(selectedB).All(pair => pair.First.Length == pair.Second.Length && pair.First.Length > 0) &&
                !selectedB[0].SequenceEqual(plainB[0]) && !selectedA[0].SequenceEqual(plainA[0]) &&
                selectedA[1].SequenceEqual(selectedB[1]) && selectedA[2].SequenceEqual(selectedB[2]) &&
                Same(native, first.ScreenBuffer.GetSnapshot(0)) && Same(direct, reference.ScreenBuffer.GetSnapshot(0)) &&
                first.ScreenBuffer.CaptureRetainedSelection()?.Text == expectedText &&
                reference.ScreenBuffer.CaptureRetainedSelection()?.Text == expectedText && Owns(),
                "actual physical native selection and independent clipboard preserve both original buffers; equal selected control paint and changed selection backdrop");
            Console.WriteLine("Native terminal frozen faint inverse preflight: exact raw C direct RGB and style, independent opaque reference and ordinary inverse controls, mounted unselected/selected paint and physical independent copies intact.");
            var unselectedEqual = plainA[0].SequenceEqual(plainB[0]);
            var selectedEqual = selectedA[0].SequenceEqual(selectedB[0]);
            if (!unselectedEqual || !selectedEqual)
                Console.WriteLine("Native terminal frozen faint inverse actual mismatch: exact mounted faint+inverse C paint differs from independent literal RGB 22,59,112 on background 40,100,200.");
            Require(unselectedEqual && selectedEqual,
                "native frozen faint inverse red: actual unselected and selected C glyph paint must equal literal resolved RGB 22,59,112 on background 40,100,200");
            Console.WriteLine("Native terminal frozen faint inverse accepted: exact native explicit RGB C paint equals frozen literal blend, before and after physical selection, with original cells and clipboard preserved.");

            bool Owns() => window.IsActive && a.IsEffectivelyVisible && b.IsEffectivelyVisible &&
                ReferenceEquals(a.Session, first) && ReferenceEquals(b.Session, reference) &&
                ReferenceEquals(TopLevel.GetTopLevel(a), window) && ReferenceEquals(TopLevel.GetTopLevel(b), window) &&
                NoTransport(first) && NoTransport(reference) && replies == 0 && titles == 0;
            void Focus(TerminalCanvas canvas)
            {
                var at = canvas.TranslatePoint(new Point(32, 90), window) ?? throw new InvalidOperationException("Detached native terminal.");
                Require(ReferenceEquals(window.InputHitTest(at), canvas), "physical pointer hit owns exact terminal canvas");
                window.MouseMove(at); window.MouseDown(at, MouseButton.Left); window.MouseUp(at, MouseButton.Left);
                WaitFor(() => canvas.IsFocused && ReferenceEquals(window.FocusManager?.GetFocusedElement(), canvas),
                    "real pointer focuses exact inert native terminal");
            }
            void KeyInput(Key key, PhysicalKey physical)
            {
                const RawInputModifiers mods = RawInputModifiers.Control | RawInputModifiers.Shift;
                window.KeyPress(key, mods, physical, null);
                window.KeyRelease(key, mods, physical, null);
                Pump(70);
            }
            void SelectAndCopy(TerminalCanvas canvas, TerminalTab owner)
            {
                Focus(canvas);
                clipboard.SetTextAsync(sentinel).GetAwaiter().GetResult();
                KeyInput(Key.A, PhysicalKey.A);
                Require(ReferenceEquals(canvas.Session, owner) &&
                    clipboard.TryGetTextAsync().GetAwaiter().GetResult() == sentinel,
                    "actual native select-all remains selection-only");
                KeyInput(Key.C, PhysicalKey.C);
                WaitFor(() => clipboard.TryGetTextAsync().GetAwaiter().GetResult() == expectedText,
                    "actual native clipboard retains exact source characters, independent of visual style");
            }
            SKColor[][] Paint(TerminalCanvas canvas)
            {
                using var frame = window.CaptureRenderedFrame() ?? throw new InvalidOperationException("No actual mounted frame.");
                using var bytes = new MemoryStream();
                frame.Save(bytes, PngBitmapEncoderOptions.Default);
                using var pixels = SKBitmap.Decode(bytes.ToArray()) ?? throw new InvalidOperationException("Invalid actual native paint.");
                var width = (double)typeof(TerminalCanvas).GetField("_cellWidth", hidden)!.GetValue(canvas)!;
                var height = (double)typeof(TerminalCanvas).GetField("_cellHeight", hidden)!.GetValue(canvas)!;
                return Enumerable.Range(0, 3).Select(row =>
                {
                    var top = canvas.TranslatePoint(new Point(14, 10 + row * height), window)
                        ?? throw new InvalidOperationException("Detached glyph rectangle.");
                    var bottom = canvas.TranslatePoint(new Point(14 + width, 10 + (row + 1) * height), window)
                        ?? throw new InvalidOperationException("Detached glyph rectangle end.");
                    var hit = canvas.TranslatePoint(new Point(14 + width / 2, 10 + (row + .5) * height), window)
                        ?? throw new InvalidOperationException("Detached glyph hit.");
                    Require(ReferenceEquals(window.InputHitTest(hit), canvas),
                        "actual sampled glyph rectangle belongs to exact mounted terminal");
                    var x0 = (int)Math.Ceiling(top.X * window.RenderScaling);
                    var y0 = (int)Math.Ceiling(top.Y * window.RenderScaling);
                    var x1 = (int)Math.Floor(bottom.X * window.RenderScaling);
                    var y1 = (int)Math.Floor(bottom.Y * window.RenderScaling);
                    Require(x0 >= 0 && y0 >= 0 && x1 <= pixels.Width && y1 <= pixels.Height && x1 > x0 && y1 > y0,
                        "actual cell rectangle is inside real native render");
                    var colors = new List<SKColor>();
                    for (var y = y0; y < y1; y++)
                        for (var x = x0; x < x1; x++) colors.Add(pixels.GetPixel(x, y));
                    return colors.ToArray();
                }).ToArray();
            }
        }
        finally { window.Close(); }
        static bool Same(TerminalRenderSnapshot x, TerminalRenderSnapshot y) =>
            (x.Columns, x.Rows, x.CursorCol, x.CursorRow, x.CursorVisible, x.ScrollbackCount,
                x.CursorBlock, x.CursorBlinking, x.DisplayForegroundRgb, x.DisplayBackgroundRgb) ==
            (y.Columns, y.Rows, y.CursorCol, y.CursorRow, y.CursorVisible, y.ScrollbackCount,
                y.CursorBlock, y.CursorBlinking, y.DisplayForegroundRgb, y.DisplayBackgroundRgb) &&
            x.RowWraps.SequenceEqual(y.RowWraps) && x.KnownHardDiagnosticRows.SequenceEqual(y.KnownHardDiagnosticRows) &&
            x.Lines.Length == y.Lines.Length && x.Lines.Zip(y.Lines).All(pair => pair.First.SequenceEqual(pair.Second));
        static bool NoTransport(TerminalTab tab) =>
            tab.WorkingDirectory is null && tab.RemoteHost is null &&
            typeof(TerminalTab).GetField("_ptySession", hidden)!.GetValue(tab) is null &&
            typeof(TerminalTab).GetField("_session", hidden)!.GetValue(tab) is null;
    }
}
