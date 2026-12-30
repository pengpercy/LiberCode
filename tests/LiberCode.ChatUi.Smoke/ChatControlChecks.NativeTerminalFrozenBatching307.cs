using System.Reflection;
using System.Text;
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
    // Frozen Ghostty core.test.ts:307. The two mounted native tabs are inert:
    // Feed is the public local screen-buffer byte path, not a PTY/output
    // cursor/replay harness. No OSC hyperlink activation or external IO.
    internal static void NativeTerminalFrozenBatching307()
    {
        Require(OperatingSystem.IsLinux(), "Linux Headless native fixture only");
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        const string sentinel = "untouched native batch clipboard";
        var inputs = new[]
        {
            new string('a', 16_383) + "🙂",
            "\u001b[3",
            "1m",
            "e",
            "\u0301界🙂",
            "\u001b[0",
            "m\r\n",
            "\u001b]8;;https://t3.codes\u001b",
            "\\link",
            "\u001b]8;;\u001b",
            "\\\u001b[?1049h",
            "alternate",
            "\u001b[?1049l",
            "\r\nend",
        };
        // Independent semantic output, not derived from either native parser.
        var expected = new string('a', 16_383) + "🙂e\u0301界🙂\nlink\nend";
        using var batched = new TerminalTab("frozen-batch-307", "Inert batched output", "");
        using var direct = new TerminalTab("frozen-direct-307", "Inert concatenated output", "");
        var a = new TerminalCanvas { Session = batched };
        var b = new TerminalCanvas { Session = direct };
        var panes = new Grid { RowDefinitions = new RowDefinitions("250,250"), Children = { a, b } };
        Grid.SetRow(b, 1);
        var window = new Window { Width = 760, Height = 580, Content = panes };
        var replies = 0;
        var titles = 0;
        batched.ScreenBuffer.ResponseRequested += _ => replies++;
        direct.ScreenBuffer.ResponseRequested += _ => replies++;
        batched.ScreenBuffer.TitleChanged += _ => titles++;
        direct.ScreenBuffer.TitleChanged += _ => titles++;
        window.Show(); window.Activate();
        try
        {
            WaitFor(() => window.IsActive && a.IsEffectivelyVisible && b.IsEffectivelyVisible &&
                a.Bounds.Width > 0 && a.Bounds.Height > 0 && a.Bounds.Size == b.Bounds.Size &&
                ReferenceEquals(a.Session, batched) && ReferenceEquals(b.Session, direct) &&
                Same(batched.ScreenBuffer.GetSnapshot(0), direct.ScreenBuffer.GetSnapshot(0)) &&
                batched.ScreenBuffer.GetSnapshot(0).Columns >= 20 && batched.ScreenBuffer.GetSnapshot(0).Rows >= 5,
                "two actual equal native terminal canvases own separate blank inert screen buffers");
            var blank = direct.ScreenBuffer.GetSnapshot(0);
            var clipboard = window.Clipboard ?? throw new InvalidOperationException("Missing isolated native clipboard.");
            var received = new StringBuilder();
            var pending = new StringBuilder();
            var batches = 0;
            for (var i = 0; i < inputs.Length; i++)
            {
                pending.Append(inputs[i]);
                if (i % 3 != 0 && i != inputs.Length - 1) continue;
                var batch = pending.ToString();
                received.Append(batch);
                batched.ScreenBuffer.Feed(Encoding.UTF8.GetBytes(batch));
                pending.Clear();
                batches++;
                Pump(45);
                Require(ReferenceEquals(a.Session, batched) && ReferenceEquals(b.Session, direct) &&
                    Same(blank, direct.ScreenBuffer.GetSnapshot(0)) && NoTransport(batched) && NoTransport(direct) &&
                    replies == 0 && titles == 0,
                    "every public byte-feed batch keeps its exact mounted owner and untouched inert peer");
                if (i == 0)
                    Require(batched.ScreenBuffer.ScrollbackCount > blank.Rows &&
                        batched.ScreenBuffer.CaptureRetainedSelection()?.Text == inputs[0],
                        "actual 16k prefix and complete wide scalar reside in the same retained native history");
                // The frozen loop publishes at 0,3,6,9,12,13. At
                // batch index 12 the alternate screen is already exited,
                // so the public rendered primary is again authoritative.
            }
            Require(batches == 6 && pending.Length == 0 && received.ToString() == string.Concat(inputs),
                "the exact frozen i%3 output grouping preserved all original source code units");
            var referenceBytes = Encoding.UTF8.GetBytes(string.Concat(inputs));
            direct.ScreenBuffer.Feed(referenceBytes);
            Pump(100);
            var liveA = batched.ScreenBuffer.GetSnapshot(0);
            var liveB = direct.ScreenBuffer.GetSnapshot(0);
            Require(liveA.ScrollbackCount > liveA.Rows && Same(liveA, liveB) &&
                batched.ScreenBuffer.CaptureRetainedSelection()?.Text == expected &&
                direct.ScreenBuffer.CaptureRetainedSelection()?.Text == expected,
                "the concatenated and exact frozen batched native output have equal final screen and exact independent complete retained text");
            for (var scroll = 0; scroll <= liveA.ScrollbackCount; scroll++)
                Require(Same(batched.ScreenBuffer.GetSourceLocationSnapshot(scroll),
                    direct.ScreenBuffer.GetSourceLocationSnapshot(scroll)),
                    "every retained native viewport has equal public cells, colors, wrap geometry and cursor state");
            // Extract each logical row exactly once from the public snapshots.
            var allRows = Enumerable.Range(1, liveA.ScrollbackCount).Reverse()
                .Select(offset => batched.ScreenBuffer.GetSnapshot(offset).Lines[0])
                .Concat(liveA.Lines).ToArray();
            var ink = allRows.SelectMany(row => row).ToArray();
            var ascii = ink.Count(cell => cell.Char == 'a' && cell.Flags == TerminalCellFlags.None && cell.Fg == 0 && cell.Bg == 0);
            var accents = ink.Where(cell => cell.Char == 'e' && cell.CombiningSuffix is not null).ToArray();
            var wideCjk = allRows.Where(row => row.Any(cell => cell.Char == '界')).Single();
            var cjkAt = Array.FindIndex(wideCjk, cell => cell.Char == '界');
            var emoji = allRows.SelectMany(row => row.Select((cell, index) => (Row: row, Cell: cell, Index: index)))
                .Where(entry => entry.Cell.HasWideScalar).ToArray();
            Require(ascii == 16_383 && accents is [{ CombiningSuffix: "\u0301", Fg: 0x01000001, Bg: 0 }] &&
                cjkAt >= 0 && cjkAt + 1 < wideCjk.Length && wideCjk[cjkAt].Fg == 0x01000001 &&
                wideCjk[cjkAt + 1].Flags.HasFlag(TerminalCellFlags.WideContinuation) && emoji.Length == 2 &&
                emoji.Select(entry => entry.Cell.Fg).SequenceEqual([0u, 0x01000001u]) &&
                emoji.All(entry => entry.Index + 1 < entry.Row.Length &&
                    entry.Row[entry.Index + 1].Flags.HasFlag(TerminalCellFlags.WideContinuation | TerminalCellFlags.ScalarContinuation)),
                "independent actual full retained cells preserve exact ASCII count, red combining mark, wide CJK and both complete emoji widths");
            var tailRow = Array.FindIndex(liveA.Lines, row => row.Length >= 3 &&
                row[0].Char == 'e' && row[1].Char == 'n' && row[2].Char == 'd' &&
                row.Take(3).All(cell => cell.Fg == 0 && cell.Bg == 0 && cell.Flags == TerminalCellFlags.None));
            Require(tailRow >= 0 && liveA.CursorRow == tailRow && liveA.CursorCol == 3 &&
                !batched.ScreenBuffer.CaptureRetainedSelection()!.Text.Contains("alternate", StringComparison.Ordinal) &&
                !batched.ScreenBuffer.CaptureRetainedSelection()!.Text.Contains("https://", StringComparison.Ordinal),
                "the final visible primary tail is exact, normal style restored, alternate and OSC metadata never copied");
            using (var frame = window.CaptureRenderedFrame() ?? throw new InvalidOperationException("No actual mounted frame."))
            using (var bytes = new MemoryStream())
            {
                frame.Save(bytes, PngBitmapEncoderOptions.Default);
                using var pixels = SKBitmap.Decode(bytes.ToArray()) ?? throw new InvalidOperationException("Invalid native frame.");
                var firstInk = Ink(a, pixels, tailRow);
                var secondInk = Ink(b, pixels, tailRow);
                Require(firstInk.Length > 0 && firstInk.Distinct().Count() > 1 && secondInk.Distinct().Count() > 1 &&
                    firstInk.SequenceEqual(secondInk),
                    "both actual mounted terminal canvases paint the same nonblank final tail glyph pixels");
            }
            Console.WriteLine("Native terminal frozen batching preflight: exact 16383 prefix, split source groups, equal all retained mounted cells and nonblank tail pixels; alternate and OSC payload inert.");

            SelectAndCopy(a, batched);
            // B has never selected any text; switching physical focus alone
            // must not copy A's independently owned retained range.
            Focus(b);
            clipboard.SetTextAsync(sentinel).GetAwaiter().GetResult();
            KeyInput(Key.C, PhysicalKey.C);
            Require(clipboard.TryGetTextAsync().GetAwaiter().GetResult() == sentinel &&
                Same(liveA, batched.ScreenBuffer.GetSnapshot(0)) && Same(liveB, direct.ScreenBuffer.GetSnapshot(0)),
                "a new exact peer focus cannot reuse the first terminal's selected retained copy");
            SelectAndCopy(b, direct);
            Require(NoTransport(batched) && NoTransport(direct) && replies == 0 && titles == 0 &&
                Same(liveA, batched.ScreenBuffer.GetSnapshot(0)) && Same(liveB, direct.ScreenBuffer.GetSnapshot(0)) &&
                batched.ScreenBuffer.CaptureRetainedSelection()?.Text == expected &&
                direct.ScreenBuffer.CaptureRetainedSelection()?.Text == expected,
                "physical selection and explicit clipboard leave both source buffers, owners, no transport and no OSC responses intact");
            Console.WriteLine("Native terminal frozen batching accepted: exact full frozen batched and concatenated visible/retained output, physical independent clipboard and no transport.");

            void Focus(TerminalCanvas canvas)
            {
                var at = canvas.TranslatePoint(new Point(32, 30), window) ?? throw new InvalidOperationException("Detached native terminal.");
                Require(ReferenceEquals(window.InputHitTest(at), canvas), "physical pointer hit owns exact terminal canvas");
                window.MouseMove(at); window.MouseDown(at, MouseButton.Left); window.MouseUp(at, MouseButton.Left);
                WaitFor(() => canvas.IsFocused && ReferenceEquals(window.FocusManager?.GetFocusedElement(), canvas),
                    "real pointer focus belongs to exact local inert canvas");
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
                    "the physical native select-all is local selection only, not a copy");
                KeyInput(Key.C, PhysicalKey.C);
                WaitFor(() => clipboard.TryGetTextAsync().GetAwaiter().GetResult() == expected,
                    "actual native clipboard contains exact independent frozen entire primary retained text");
            }
            SKColor[] Ink(TerminalCanvas canvas, SKBitmap pixels, int row)
            {
                var width = (double)typeof(TerminalCanvas).GetField("_cellWidth", hidden)!.GetValue(canvas)!;
                var height = (double)typeof(TerminalCanvas).GetField("_cellHeight", hidden)!.GetValue(canvas)!;
                var top = canvas.TranslatePoint(new Point(14, 10 + row * height), window)
                    ?? throw new InvalidOperationException("Detached actual terminal ink.");
                var bottom = canvas.TranslatePoint(new Point(14 + 3 * width, 10 + (row + 1) * height), window)
                    ?? throw new InvalidOperationException("Detached actual terminal ink end.");
                var hit = canvas.TranslatePoint(new Point(14 + width / 2, 10 + (row + .5) * height), window)
                    ?? throw new InvalidOperationException("Detached actual terminal hit.");
                Require(ReferenceEquals(window.InputHitTest(hit), canvas),
                    "final actual glyph rectangle belongs to the exact mounted terminal");
                var x0 = (int)Math.Ceiling(top.X * window.RenderScaling);
                var y0 = (int)Math.Ceiling(top.Y * window.RenderScaling);
                var x1 = (int)Math.Floor(bottom.X * window.RenderScaling);
                var y1 = (int)Math.Floor(bottom.Y * window.RenderScaling);
                Require(x0 >= 0 && y0 >= 0 && x1 <= pixels.Width && y1 <= pixels.Height && x1 > x0 && y1 > y0,
                    "real glyph sampling rectangle is inside the rendered native frame");
                var colors = new List<SKColor>();
                for (var y = y0; y < y1; y++)
                    for (var x = x0; x < x1; x++) colors.Add(pixels.GetPixel(x, y));
                return colors.ToArray();
            }
        }
        finally { window.Close(); }

        // RetainedSelectionVersion deliberately differs between Feed counts;
        // it is owner-local invalidation, not a rendered output property.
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
