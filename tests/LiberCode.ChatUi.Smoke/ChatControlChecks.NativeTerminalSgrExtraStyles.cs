using System.Reflection;
using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Input.Raw;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using LiberCode.Controls;
using LiberCode.Core.Orchestration;
using LiberCode.Core.Terminal;
using LiberCode.ViewModels;
using SkiaSharp;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Frozen ghostty/core.test.ts:189 style subset and real native paint.
    // Inert local output only; conceal is a display style, not a copy ACL.
    internal static void NativeTerminalSgrExtraStyles()
    {
        Require(OperatingSystem.IsLinux(), "Linux native Headless terminal paint fixture");
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const int conceal = 1 << 8, strike = 1 << 9, overline = 1 << 10;
        const int added = conceal | strike | overline;
        const string colors = "\x1b[38;2;250;10;200;48;2;9;8;7m";
        const string concealedStyle = "\x1b[4;8;9;53m";
        var background = new SKColor(9, 8, 7);
        using var tab = new TerminalTab("native-extra-style-a", "Inert style fixture", "");
        using var peer = new TerminalTab("native-extra-style-b", "Inert peer", "");
        var canvas = new TerminalCanvas { Session = tab };
        var window = new Window { Width = 760, Height = 460, Content = canvas };
        var replies = 0;
        tab.ScreenBuffer.ResponseRequested += _ => replies++;
        peer.ScreenBuffer.ResponseRequested += _ => replies++;
        var launches = new List<Uri>();
        MainWindowViewModel? linkWorkspace = null;
        ChatBrowserLink.SetLauncher(window, launches.Add);
        window.Show(); window.Activate();
        try
        {
            WaitFor(() => window.IsActive && canvas.IsEffectivelyVisible && canvas.Bounds.Height > 0 &&
                ReferenceEquals(canvas.Session, tab), "actual native terminal paint owns the exact inert buffer");
            var grapheme = "e" + new string('\u0301', 64);
            tab.ScreenBuffer.FeedText("\x1b[?25l\x1b[1;3;4;8;9;53;38;2;123;45;67;48;2;9;8;7m" +
                grapheme + "\x1b[0m界🙂");
            tab.ScreenBuffer.FeedText("\x1b[2;1H" + colors + "X" + concealedStyle + "X\x1b[28;29;55;24mX\x1b[0m");
            Pump(100);
            var frozen = tab.ScreenBuffer.GetSnapshot(0).Lines[0];
            var core = frozen[0];
            Require(core.Char == 'e' && core.CombiningSuffix == new string('\u0301', 64) &&
                core.Fg == 0x027b2d43 && core.Bg == 0x02090807 &&
                core.Flags.HasFlag(TerminalCellFlags.Bold) && core.Flags.HasFlag(TerminalCellFlags.Italic) &&
                core.Flags.HasFlag(TerminalCellFlags.Underline) && frozen[1].Char == '界' &&
                frozen[2].Flags.HasFlag(TerminalCellFlags.WideContinuation) && frozen[3].HasWideScalar &&
                frozen[4].Flags.HasFlag(TerminalCellFlags.WideContinuation) &&
                VtScreenBuffer.CaptureTextInSnapshot(tab.ScreenBuffer.GetSnapshot(0), 0, 0, 0, 4, 0).Text == grapheme + "界🙂",
                "exact frozen combining and wide cells, original colors and supported styles remain in native cached text");
            var row = tab.ScreenBuffer.GetSnapshot(0).Lines[1];
            Require(row[0].Char == 'X' && row[1].Char == 'X' && row[2].Char == 'X' &&
                row.Take(3).All(cell => cell.Fg == 0x02fa0ac8 && cell.Bg == 0x02090807),
                "actual terminal parsed three distinct literal glyphs and their exact explicit colors");
            using (var paint = Capture())
            {
                var first = CellPixels(paint, 1, 0);
                var middle = CellPixels(paint, 1, 1);
                var last = CellPixels(paint, 1, 2);
                Require(Ink(first) > 0 && Ink(last) > 0 && first.Pixels.Contains(background) &&
                    last.Pixels.Contains(background) && Inert(tab) && Inert(peer) && replies == 0,
                    "actual visible before/after glyph controls have text ink and exact surrounding background");
                Console.WriteLine($"Native SGR managed cell size: {Unsafe.SizeOf<TerminalCell>()} bytes.");
                Console.WriteLine("Native SGR extra styles preflight: exact frozen combining/wide cells and original colors, visible native glyph controls, no terminal transport.");
                if (Ink(middle) > 0 && ((int)row[1].Flags & added) == 0)
                    Console.WriteLine("Native SGR extra styles old outcome: concealed literal cell still paints real foreground ink.");
                Require(Ink(middle) == 0,
                    "native SGR conceal red: actual concealed terminal glyph and decorations must not paint any foreground ink");
            }
            Require(((int)core.Flags & added) == added && ((int)row[1].Flags & added) == added &&
                ((int)row[2].Flags & added) == 0 && core.CombiningSuffix?.Length == 64,
                "frozen native cell flags retain conceal, strike, overline with ordinary independent style reset");

            // Spaces are real cached cells too. SGR28 removes conceal only;
            // 29 and 55 each retire their exact independent decoration.
            tab.ScreenBuffer.FeedText("\x1b[3;1H" + colors + "\x1b[8;9;53m \x1b[28m \x1b[29m \x1b[55m \x1b[0m");
            Pump(75);
            row = tab.ScreenBuffer.GetSnapshot(0).Lines[2];
            Require(row.Take(4).All(cell => cell.Char == ' ' && cell.Bg == 0x02090807) &&
                ((int)row[0].Flags & added) == added && ((int)row[1].Flags & added) == (strike | overline) &&
                ((int)row[2].Flags & added) == overline && ((int)row[3].Flags & added) == 0,
                "SGR28, 29 and 55 preserve original source spaces and retire only their own flags");
            using (var paint = Capture())
            {
                var hiddenCell = CellPixels(paint, 2, 0);
                var both = CellPixels(paint, 2, 1);
                var upper = CellPixels(paint, 2, 2);
                var blank = CellPixels(paint, 2, 3);
                Require(Ink(hiddenCell) == 0 && Ink(blank) == 0 && Ink(both) > Ink(upper) && Ink(upper) > 0 &&
                    both.InkRows.Length > 1 && both.InkRows[^1] - both.InkRows[0] > both.Height / 4 &&
                    upper.InkRows.All(y => y <= 3),
                    "actual native concealed space has no decoration; overline and separate middle strike paint exactly in their expected vertical bands");
            }
            tab.ScreenBuffer.FeedText("\x1b[3;5H" + colors + "\x1b[8:1;9:0;53:1mX\x1b[0m");
            Pump(65);
            Require(((int)tab.ScreenBuffer.GetSnapshot(0).Lines[2][4].Flags & added) == 0,
                "unsupported colon operands are not reinterpreted as ordinary new style toggles");
            using (var paint = Capture()) Require(Ink(CellPixels(paint, 2, 4)) > 0, "unsupported style remains visibly ordinary");
            Console.WriteLine("Native SGR extra styles vector: exact combined conceal/strike/overline flags, visible strike and overline pixels on spaces, independent reset and malformed refusal.");

            // The real filled cursor remains visible but cannot recolor a
            // concealed glyph into its contrasting foreground. Compare the
            // same coordinate and same style with a concealed space instead.
            Require(canvas.Focus() && canvas.IsFocused, "actual native terminal owns cursor focus");
            tab.ScreenBuffer.FeedText("\x1b[?25h\x1b[2 q\x1b[2;2H");
            Pump(80);
            CellPaint cursorOnConcealed;
            using (var paint = Capture()) cursorOnConcealed = CellPixels(paint, 1, 1);
            Require(Ink(cursorOnConcealed) > 0 && tab.ScreenBuffer.GetSnapshot(0) is { CursorBlock: true, CursorRow: 1, CursorCol: 1 },
                "actual steady filled cursor is rendered behind the concealed glyph");
            tab.ScreenBuffer.FeedText(colors + concealedStyle + " " + "\x1b[2;2H");
            Pump(80);
            using (var paint = Capture())
                Require(cursorOnConcealed.Pixels.SequenceEqual(CellPixels(paint, 1, 1).Pixels),
                    "concealed glyph under real filled cursor is pixel-identical to concealed blank at same coordinate");
            tab.ScreenBuffer.FeedText("\x1b[?25l\x1b[0m\x1b[4;1H" + colors + concealedStyle + "X \x1b[0m");
            Pump(80);
            var start = CenterCell(3, 0); var end = CenterCell(3, 1);
            Require(Hits(start) && Hits(end), "actual native concealed selection endpoints physically hit the canvas");
            window.MouseMove(start); window.MouseDown(start, MouseButton.Left);
            window.MouseMove(end, RawInputModifiers.LeftMouseButton); window.MouseUp(end, MouseButton.Left); Pump(75);
            Require(canvas.IsFocused && typeof(TerminalCanvas).GetMethod("CaptureTerminalSelection", hidden)!.Invoke(canvas, [tab]) is
                ValueTuple<int, int, string> selected && selected.Item3 == "X", "physical ordinary selection retains exact raw synthetic concealed text");
            using (var paint = Capture())
            {
                var selectedGlyph = CellPixels(paint, 3, 0);
                var selectedBlank = CellPixels(paint, 3, 1);
                Require(selectedGlyph.Pixels.Distinct().Count() == 1 && selectedBlank.Pixels.Distinct().Count() == 1 &&
                    selectedGlyph.Pixels[0] == selectedBlank.Pixels[0] && selectedGlyph.Pixels[0] != background,
                    "actual selected concealed glyph and selected blank show only identical selection overlay, no foreground leak");
            }
            var clipboard = window.Clipboard ?? throw new InvalidOperationException("Missing isolated native clipboard");
            clipboard.SetTextAsync("untouched synthetic sentinel").GetAwaiter().GetResult();
            window.KeyPress(Key.C, RawInputModifiers.Control | RawInputModifiers.Shift, PhysicalKey.C, "C");
            window.KeyRelease(Key.C, RawInputModifiers.Control | RawInputModifiers.Shift, PhysicalKey.C, "C"); Pump(75);
            Require(clipboard.TryGetTextAsync().GetAwaiter().GetResult() == "X" && Inert(tab),
                "explicit user copy still returns the synthetic raw selected text; conceal is display only");
            Console.WriteLine("Native SGR extra styles ownership vector: actual cursor and selection conceal all foreground ink, explicit raw text copy unchanged.");

            // Concealed address bytes no longer create a clickable or copy-path
            // target, including a partially visible address, without granting
            // different path or browser authority. Use only inert URI sink.
            // The native printed-web pointer route requires an exact
            // MainWindowViewModel DataContext. Install a local in-memory
            // static workspace only for this final physical link vector;
            // the earlier paint/preflight and raw-copy evidence stay unchanged.
            var workspace = new MainWindowViewModel(new InMemoryOrchestrationEngine(), staticPreview: true);
            linkWorkspace = workspace;
            typeof(SettingsViewModel).GetMethod("StopProviderBackgroundRefresh", hidden)!.Invoke(workspace.Settings, null);
            workspace.Terminals.Add(tab); workspace.Terminals.Add(peer);
            workspace.ActiveTerminal = tab;
            workspace.IsTerminalOpen = true;
            canvas.DataContext = workspace;
            Require(ReferenceEquals(canvas.DataContext, workspace) && ReferenceEquals(workspace.ActiveTerminal, tab) &&
                workspace.Terminals.Contains(tab) && workspace.Terminals.Contains(peer) && Inert(tab) && Inert(peer),
                "actual native printed-web route now has the exact inert workspace context and original terminal");
            tab.ScreenBuffer.ClearAll();
            const string hiddenUrl = "https://example.com/hidden";
            const string visibleUrl = "https://example.com/visible";
            const string compiler = "./main.go:10:5: undefined: x";
            const string path = "~/synthetic.txt";
            tab.ScreenBuffer.FeedText("\x1b[?25l\x1b[0m\x1b[8m" + hiddenUrl + "\x1b[0m\r\n" +
                "https://example.com/\x1b[8mhidden\x1b[0m\r\n\x1b[8m" + compiler + "\x1b[0m\r\n\x1b[8m" + path +
                "\x1b[0m\r\n" + visibleUrl + "\r\n" + compiler + "\r\n" + path);
            Pump(90);
            var frame = tab.ScreenBuffer.GetSourceLocationSnapshot(0);
            Require(Enumerable.Range(0, hiddenUrl.Length).All(col => TerminalPrintedWebLink.AtCell(frame, (0, col)) is null &&
                    TerminalPrintedWebLink.AtCell(frame, (1, col)) is null) &&
                Enumerable.Range(0, compiler.Length).All(col => TerminalCompilerLink.AtCell(frame, (2, col)) is null) &&
                Enumerable.Range(0, path.Length).All(col => TerminalPrintedPath.AtCell(frame, (3, col)) is null),
                "actual raw hidden or partially concealed native rows never authorize printable URL/source/path hits");
            Require(TerminalPrintedWebLink.AtCell(frame, (4, 3))?.Uri.AbsoluteUri == visibleUrl &&
                TerminalCompilerLink.AtCell(frame, (5, 3)) is { Path: "./main.go", Line: 10, Column: 5 } &&
                TerminalPrintedPath.AtCell(frame, (6, 3))?.Text == path,
                "exact separate ordinary visible addresses retain their original lexical hits");
            var wrapped = new VtScreenBuffer(20, 8);
            wrapped.FeedText("https://example.com/\x1b[8mhidden\x1b[0m");
            var wrappedFrame = wrapped.GetSnapshot(0);
            Require(TerminalLogicalLink.IsSoftWrapped(wrappedFrame, 0) &&
                TerminalLogicalLink.Collect(wrappedFrame, 0) is null &&
                TerminalPrintedWebLink.AtCell(wrappedFrame, (0, 3)) is null &&
                TerminalPrintedWebLink.AtCell(wrappedFrame, (1, 0)) is null,
                "actual logical wrapped grid with concealed suffix cannot reconstruct a shorter invisible address");
            ClickAddress(4, 3);
            Require(launches.Count == 1 && launches[0].AbsoluteUri == visibleUrl &&
                ReferenceEquals(canvas.DataContext, workspace) && workspace.ActiveInspectorFile is null,
                "ordinary visible physical address establishes the exact actual workspace URI sink first");
            ClickAddress(0, 3); ClickAddress(1, 3);
            Require(launches.Count == 1 && launches[0].AbsoluteUri == visibleUrl,
                "physical modifier gesture over hidden or partly visible addresses cannot reach the proven active URI sink");
            ClickAddress(4, 3);
            Require(launches.Count == 2 && launches.All(uri => uri.AbsoluteUri == visibleUrl) &&
                workspace.ActiveInspectorFile is null && workspace.OpenFiles.Count == 0,
                "fresh ordinary visible address still reaches only the explicitly injected inert URI sink");
            Console.WriteLine("Native SGR hidden link physical vector: actual owned workspace and positive visible URI sink before and after concealed/partial refusal.");
            workspace.ActiveTerminal = peer;
            canvas.Session = peer; peer.ScreenBuffer.FeedText("plain peer"); Pump(70);
            Require(((int)peer.ScreenBuffer.GetSnapshot(0).Lines[0][0].Flags & added) == 0 &&
                ReferenceEquals(canvas.Session, peer) && Inert(tab) && Inert(peer) && replies == 0,
                "another exact terminal owns independent default styles and no terminal responses");
            Console.WriteLine("Native SGR extra styles accepted: actual conceal/strike/overline and independent reset, raw selection unchanged, hidden address refusal and exact visible URI sink.");

            bool Hits(Point p) => window.InputHitTest(p) is Visual hit && (ReferenceEquals(hit, canvas) || canvas.IsVisualAncestorOf(hit));
            void ClickAddress(int r, int c)
            {
                var point = CenterCell(r, c);
                Require(Hits(point), "actual modifier pointer hit belongs to the mounted terminal");
                window.MouseMove(point, RawInputModifiers.Control);
                window.MouseDown(point, MouseButton.Left, RawInputModifiers.Control);
                window.MouseUp(point, MouseButton.Left, RawInputModifiers.Control); Pump(140);
            }
            Point CenterCell(int r, int c) => At(14 + (c + .5) * Width(), 10 + (r + .5) * Height());
            Point At(double x, double y) => canvas.TranslatePoint(new Point(x, y), window) ?? throw new InvalidOperationException("Detached canvas");
            double Width() => (double)typeof(TerminalCanvas).GetField("_cellWidth", hidden)!.GetValue(canvas)!;
            double Height() => (double)typeof(TerminalCanvas).GetField("_cellHeight", hidden)!.GetValue(canvas)!;
            SKBitmap Capture()
            {
                using var native = window.CaptureRenderedFrame() ?? throw new InvalidOperationException("Missing actual native frame");
                using var bytes = new MemoryStream(); native.Save(bytes, PngBitmapEncoderOptions.Default);
                return SKBitmap.Decode(bytes.ToArray()) ?? throw new InvalidOperationException("Invalid captured native pixel frame");
            }
            CellPaint CellPixels(SKBitmap pixels, int r, int c)
            {
                Require(Hits(CenterCell(r, c)), "sampled cell is in the actual painted native terminal");
                var top = At(14 + c * Width(), 10 + r * Height());
                var bottom = At(14 + (c + 1) * Width(), 10 + (r + 1) * Height());
                var scale = window.RenderScaling;
                var x0 = (int)Math.Ceiling(top.X * scale) + 1;
                var x1 = (int)Math.Floor(bottom.X * scale) - 1;
                var y0 = (int)Math.Ceiling(top.Y * scale);
                var y1 = (int)Math.Floor(bottom.Y * scale) - 1;
                Require(x1 > x0 && y1 > y0 && x0 >= 0 && y0 >= 0 && x1 < pixels.Width && y1 < pixels.Height,
                    "pixel region lies fully inside actual cell frame");
                var colors = new List<SKColor>(); var inkRows = new List<int>();
                for (var y = y0; y <= y1; y++)
                {
                    var ink = false;
                    for (var x = x0; x <= x1; x++)
                    {
                        var color = pixels.GetPixel(x, y); colors.Add(color); ink |= color != background;
                    }
                    if (ink) inkRows.Add(y - y0);
                }
                return new(colors.ToArray(), inkRows.ToArray(), y1 - y0 + 1);
            }
            int Ink(CellPaint cell) => cell.Pixels.Count(color => color != background);
        }
        finally
        {
            window.Close();
            if (linkWorkspace is not null)
                typeof(MainWindowViewModel).GetMethod("CloseOrchestration", hidden)!.Invoke(linkWorkspace, null);
        }

        static bool Inert(TerminalTab owner) => typeof(TerminalTab).GetField("_ptySession", hidden)!.GetValue(owner) is null &&
            typeof(TerminalTab).GetField("_session", hidden)!.GetValue(owner) is null;
    }

    private sealed record CellPaint(SKColor[] Pixels, int[] InkRows, int Height);
}
