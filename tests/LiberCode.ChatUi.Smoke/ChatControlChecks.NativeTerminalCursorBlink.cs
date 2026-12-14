using System.Diagnostics;
using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.Threading;
using LiberCode.Controls;
using LiberCode.ViewModels;
using SkiaSharp;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Frozen renderer.browser.test.ts:51-83. No working directory, shell, PTY or clipboard.
    internal static void NativeTerminalCursorBlink()
    {
        using var tab = new TerminalTab("blink", "Inert cursor raster", "");
        var canvas = new TerminalCanvas { Session = tab };
        var window = new Window { Width = 240, Height = 140, Content = canvas };
        window.Show();
        try
        {
            Pump(80);
            canvas.Focus(NavigationMethod.Tab);
            Pump(40);
            Require(canvas.IsFocused && canvas.IsEffectivelyVisible, "the mounted terminal owns real keyboard focus");
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
            var cellWidth = (double)typeof(TerminalCanvas).GetField("_cellWidth", flags)!.GetValue(canvas)!;
            var cellHeight = (double)typeof(TerminalCanvas).GetField("_cellHeight", flags)!.GetValue(canvas)!;
            // Crop just the native left padding from the retained targets. The mounted
            // window still samples the same cell in unmodified canvas coordinates.
            const double cropX = 14;
            var left = 2 * cellWidth;
            var top = 10 + cellHeight;
            var background = canvas.ActualThemeVariant == ThemeVariant.Dark
                ? new SKColor(23, 23, 25) : new SKColor(252, 252, 252);
            Require(cellWidth > 0 && cellHeight > 0 && left + cellWidth <= 40 && top + cellHeight <= 60 &&
                canvas.Bounds.Width >= cropX + 40 && canvas.Bounds.Height >= 60,
                $"The 40 x 60 DIP crop must contain the full cursor cell: cell={cellWidth}x{cellHeight}, bounds={canvas.Bounds}.");
            CheckStyle(bar: true);
            CheckStyle(bar: false);

            void CheckStyle(bool bar)
            {
                using var small = new RenderTargetBitmap(new PixelSize(50, 75), new Vector(96, 96));
                using var large = new RenderTargetBitmap(new PixelSize(88, 132), new Vector(96, 96));
                tab.ScreenBuffer.FeedText(bar ? "\u001b[2;3H\u001b[5 q" : "\u001b[2;3H\u001b[1 q");
                Pump(40);
                Require(Presented(), "a focused blinking cursor starts visible in the live window");
                var first = Pair(initial: true);
                Require(first.Small > 0 && first.Large > 0, "the initial cursor paints both fractional raster targets");

                // No writes, layout mutations, focus change or manual phase control between frames.
                // Detect a real window repaint before the very next draw into each retained target.
                var disappeared = WaitForPhase(false);
                var second = Pair(initial: false);
                Require(disappeared && second == (0, 0),
                    "the focused blinking cursor erases every pixel on both retained fractional surfaces");
                Require(WaitForPhase(true) && Pair(initial: false) == first,
                    "the following timer phase restores both bar or block ink counts");

                // Independent negative control: same position and geometry, now explicitly steady.
                tab.ScreenBuffer.FeedText(bar ? "\u001b[6 q" : "\u001b[2 q");
                Pump(40);
                var stable = Stopwatch.StartNew();
                var samples = 0;
                do
                {
                    Tick();
                    Require(Presented() && Pair(initial: false) == first,
                        "an explicitly steady cursor stays painted beyond two blink intervals");
                    samples++;
                } while (stable.ElapsedMilliseconds < 1100);
                Require(samples >= 4, "the steady cursor had multiple live samples");

                (int Small, int Large) Pair(bool initial) =>
                    (Draw(small, 1.25, initial), Draw(large, 2.2, initial));

                int Draw(RenderTargetBitmap target, double scale, bool initial)
                {
                    // Keep the same backing pixels, including an untouched 1px opaque padding
                    // strip on subsequent draws. A clear-to-transparent would fail the strip.
                    using (var context = target.CreateDrawingContext(clear: false))
                    {
                        var x = initial ? 0 : 1;
                        using var clip = context.PushClip(new Rect(x, 0, target.PixelSize.Width - x, target.PixelSize.Height));
                        using var transform = context.PushTransform(new Matrix(scale, 0, 0, scale, -cropX * scale, 0));
                        canvas.Render(context);
                    }
                    using var pixels = Decode(target);
                    Require(pixels.Width == Math.Round(40 * scale) && pixels.Height == Math.Round(60 * scale),
                        "the fractional terminal target retained its physical pixel dimensions");
                    var count = 0;
                    var right = left + (bar ? 2 : cellWidth);
                    for (var y = 0; y < pixels.Height; y++)
                    for (var x = 0; x < pixels.Width; x++)
                    {
                        var pixel = pixels.GetPixel(x, y);
                        Require(pixel.Alpha == 255, "the retained target was not cleared, including its untouched edge");
                        if (pixel == background) continue;
                        Require(x >= Math.Floor(left * scale) && x < Math.Ceiling(right * scale) &&
                            y >= Math.Floor(top * scale) && y < Math.Ceiling((top + cellHeight) * scale),
                            "all non-background pixels lie within the exact cursor footprint");
                        count++;
                    }
                    if (count > 0)
                    {
                        var probeY = (int)((top + cellHeight / 2) * scale);
                        Require(pixels.GetPixel((int)((left + 1) * scale), probeY) != background &&
                            (pixels.GetPixel((int)((left + cellWidth / 2 + 0.5) * scale), probeY) == background) == bar,
                            "the on frame discriminates the two-DIP bar from a filled cell");
                    }
                    return count;
                }
            }

            bool WaitForPhase(bool on)
            {
                var until = Stopwatch.StartNew();
                do
                {
                    Tick();
                    if (Presented() == on) return true;
                } while (until.ElapsedMilliseconds < 2400);
                return false;
            }

            bool Presented()
            {
                var screen = tab.ScreenBuffer.GetSnapshot(0);
                Require(canvas.IsFocused && canvas.IsEffectivelyVisible && ReferenceEquals(canvas.Session, tab) &&
                    screen is { CursorVisible: true, CursorCol: 2, CursorRow: 1, ScrollbackCount: 0 } &&
                    screen.Lines[1][2].Char == ' ', "the same visible, blank terminal cell owns every sample");
                using var frame = window.CaptureRenderedFrame()
                    ?? throw new InvalidOperationException("Missing live headless terminal frame.");
                using var pixels = Decode(frame);
                var at = canvas.TranslatePoint(new Point(cropX + left + 1, top + cellHeight / 2), window)
                    ?? throw new InvalidOperationException("Detached terminal during cursor sampling.");
                var x = (int)(at.X * window.RenderScaling);
                var y = (int)(at.Y * window.RenderScaling);
                Require(x >= 3 && x < pixels.Width && y >= 0 && y < pixels.Height &&
                    pixels.GetPixel(x - 3, y) == background && pixels.GetPixel(x, y).Alpha == 255,
                    "the live cursor probe and its neighboring background are on the terminal");
                return pixels.GetPixel(x, y) != background;
            }
        }
        finally { window.Close(); }

        static void Tick()
        {
            // Render pumping alone does not dispatch Avalonia timers. Sample more often than 500 ms.
            using var stop = new CancellationTokenSource(TimeSpan.FromMilliseconds(36));
            Dispatcher.UIThread.MainLoop(stop.Token);
            Pump(8);
        }

        static SKBitmap Decode(Bitmap source)
        {
            using var bytes = new MemoryStream();
            source.Save(bytes, PngBitmapEncoderOptions.Default);
            return SKBitmap.Decode(bytes.ToArray()) ?? throw new InvalidOperationException("Invalid in-memory terminal frame.");
        }
    }
}
