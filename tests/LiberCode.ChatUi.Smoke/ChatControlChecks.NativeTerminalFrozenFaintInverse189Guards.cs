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
    // Independent paint controls for combinations outside the exact
    // explicit-RGB inverse+faint branch. No shell or transport.
    internal static void NativeTerminalFrozenFaintInverse189Guards()
    {
        Require(OperatingSystem.IsLinux(), "Linux Headless native terminal paint fixture only");
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const TerminalCellFlags dimInverse = TerminalCellFlags.Dim | TerminalCellFlags.Inverse;
        const string sentinel = "untouched legacy dim native clipboard";
        const string expectedText = "█\nR\nG\nD\nF\nP\nI";
        using var first = new TerminalTab("frozen-faint-guards-189", "Inert legacy style guard", "");
        using var reference = new TerminalTab("frozen-faint-guard-reference-189", "Independent legacy color reference", "");
        var a = new TerminalCanvas { Session = first };
        var b = new TerminalCanvas { Session = reference };
        var panes = new Grid { RowDefinitions = new RowDefinitions("220,220"), Children = { a, b } };
        Grid.SetRow(b, 1);
        var window = new Window { Width = 660, Height = 510, Content = panes };
        var replies = 0;
        var titles = 0;
        first.ScreenBuffer.ResponseRequested += _ => replies++;
        reference.ScreenBuffer.ResponseRequested += _ => replies++;
        first.ScreenBuffer.TitleChanged += _ => titles++;
        reference.ScreenBuffer.TitleChanged += _ => titles++;
        window.Show(); window.Activate();
        try
        {
            WaitFor(() => Owns() && a.Bounds.Size == b.Bounds.Size && a.Bounds.Width > 0 &&
                first.ScreenBuffer.GetSnapshot(0).Rows >= 8 &&
                first.ScreenBuffer.GetSnapshot(0).Rows == reference.ScreenBuffer.GetSnapshot(0).Rows &&
                first.ScreenBuffer.GetSnapshot(0).Columns == reference.ScreenBuffer.GetSnapshot(0).Columns,
                "actual equal mounted native terminal guard canvases");
            var dark = a.ActualThemeVariant == ThemeVariant.Dark;
            Require(a.ActualThemeVariant == b.ActualThemeVariant &&
                (a.ActualThemeVariant == ThemeVariant.Light || dark), "both actual canvases use the exact same native theme");
            var red = dark ? new SKColor(248, 113, 113) : new SKColor(201, 42, 42);
            var blue = dark ? new SKColor(96, 165, 250) : new SKColor(9, 105, 218);
            var defaultBackground = dark ? new SKColor(23, 23, 25) : SKColors.White;
            var defaultForeground = dark ? new SKColor(228, 228, 231) : new SKColor(24, 24, 27);
            var black = SKColors.Black;
            var white = SKColors.White;
            var gray = new SKColor(135, 135, 135);
            // The diagnostic measured actual native solid-block pixels
            // at opaque framebuffer RGB135 (120 pixels in each exact cell),
            // rather than equating the 140 brush alpha to raster output.
            // The separate official baseline must reproduce the exact
            // raster and selection divergence from a literal opaque reference.
            var nativeRows = new[]
            {
                "\u001b[2;38;2;255;255;255;48;2;0;0;0m█\u001b[0m",
                "\u001b[2;7;38;2;0;0;0;41mR\u001b[0m",
                "\u001b[2;7;31;48;2;255;255;255mG\u001b[0m",
                "\u001b[2;7;38;2;0;0;0;49mD\u001b[0m",
                "\u001b[2;7;39;48;2;255;255;255mF\u001b[0m",
                "\u001b[2;7;31;44mP\u001b[0m",
                "\u001b[7;38;2;40;100;200;48;2;12;34;56mI\u001b[0m",
            };
            // Equivalent old style through ordinary noninverse faint
            // references, with literal independent native theme constants.
            var referenceRows = new[]
            {
                Direct(gray, black, '█', dim: false),
                Direct(red, black, 'R', dim: true),
                Direct(white, red, 'G', dim: true),
                Direct(defaultBackground, black, 'D', dim: true),
                Direct(white, defaultForeground, 'F', dim: true),
                Direct(blue, red, 'P', dim: true),
                Direct(new(12, 34, 56), new(40, 100, 200), 'I', dim: false),
            };
            first.ScreenBuffer.FeedText("\u001b[?25l" + string.Join("\r\n", nativeRows));
            reference.ScreenBuffer.FeedText("\u001b[?25l" + string.Join("\r\n", referenceRows));
            Pump(100);
            var native = first.ScreenBuffer.GetSnapshot(0);
            var direct = reference.ScreenBuffer.GetSnapshot(0);
            var cells = native.Lines.Take(7).Select(row => row[0]).ToArray();
            Require(cells is [
                    { Char: '█', Fg: 0x02ffffff, Bg: 0x02000000, Flags: TerminalCellFlags.Dim },
                    { Char: 'R', Fg: 0x02000000, Bg: 0x01000001, Flags: dimInverse },
                    { Char: 'G', Fg: 0x01000001, Bg: 0x02ffffff, Flags: dimInverse },
                    { Char: 'D', Fg: 0x02000000, Bg: 0, Flags: dimInverse },
                    { Char: 'F', Fg: 0, Bg: 0x02ffffff, Flags: dimInverse },
                    { Char: 'P', Fg: 0x01000001, Bg: 0x01000004, Flags: dimInverse },
                    { Char: 'I', Fg: 0x022864c8, Bg: 0x020c2238, Flags: TerminalCellFlags.Inverse }
                ] && !native.CursorVisible && !direct.CursorVisible &&
                first.ScreenBuffer.CaptureRetainedSelection()?.Text == expectedText &&
                reference.ScreenBuffer.CaptureRetainedSelection()?.Text == expectedText && Owns(),
                "actual native guard matrix retains exact normal faint, palette/default mixed inverse and ordinary inverse source cells");
            var plainA = Paint(a);
            var plainB = Paint(b);
            Require(plainA.Length == 7 && plainB.Length == 7 &&
                plainA.Zip(plainB).All(pair => pair.First.Length == pair.Second.Length && pair.First.Length > 0) &&
                plainA[0].Count(pixel => pixel == gray) == 120 &&
                plainB[0].Count(pixel => pixel == gray) == 120 &&
                Enumerable.Range(1, 6).All(row => plainA[row].Distinct().Count() > 1 &&
                    plainA[row].SequenceEqual(plainB[row])),
                "ordinary noninverse faint retains exact measured legacy framebuffer RGB135 and all mixed/default/indexed inverse colors retain exact old paint");

            var clipboard = window.Clipboard ?? throw new InvalidOperationException("Missing native clipboard.");
            SelectAndCopy(a, first);
            var selectedA = Paint(a);
            SelectAndCopy(b, reference);
            var selectedB = Paint(b);
            Require(!selectedA[0].SequenceEqual(selectedB[0]) &&
                !selectedA[0].SequenceEqual(plainA[0]) &&
                Enumerable.Range(1, 6).All(row => selectedA[row].SequenceEqual(selectedB[row])) &&
                Same(native, first.ScreenBuffer.GetSnapshot(0)) && Same(direct, reference.ScreenBuffer.GetSnapshot(0)) &&
                first.ScreenBuffer.CaptureRetainedSelection()?.Text == expectedText &&
                reference.ScreenBuffer.CaptureRetainedSelection()?.Text == expectedText && Owns(),
                "legacy normal faint remains translucent with physical selection; mixed/default/indexed and ordinary inverse paint and both retained copies remain unchanged");
            Console.WriteLine("Native terminal frozen faint inverse guards accepted: ordinary faint alpha and inverse/default/indexed mixed RGB remain exact before and after physical selection, no source or transport change.");

            static string Direct(SKColor foreground, SKColor background, char ch, bool dim) =>
                FormattableString.Invariant($"\u001b[{(dim ? "2;" : "")}38;2;{foreground.Red};{foreground.Green};{foreground.Blue};48;2;{background.Red};{background.Green};{background.Blue}m{ch}\u001b[0m");

            bool Owns() => window.IsActive && a.IsEffectivelyVisible && b.IsEffectivelyVisible &&
                ReferenceEquals(a.Session, first) && ReferenceEquals(b.Session, reference) &&
                ReferenceEquals(TopLevel.GetTopLevel(a), window) && ReferenceEquals(TopLevel.GetTopLevel(b), window) &&
                NoTransport(first) && NoTransport(reference) && replies == 0 && titles == 0;
            void Focus(TerminalCanvas canvas)
            {
                var at = canvas.TranslatePoint(new Point(32, 190), window) ?? throw new InvalidOperationException("Detached native terminal.");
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
                return Enumerable.Range(0, 7).Select(row =>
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
