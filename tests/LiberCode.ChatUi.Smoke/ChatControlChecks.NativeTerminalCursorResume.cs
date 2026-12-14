using System.Diagnostics;
using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.Threading;
using LiberCode.Controls;
using LiberCode.ViewModels;
using SkiaSharp;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeTerminalCursorResume()
    {
        using var tab = new TerminalTab("resume", "Inert, no echo", "");
        var canvas = new TerminalCanvas { Session = tab };
        var window = new Window { Width = 240, Height = 140, Content = canvas };
        window.Show();
        try
        {
            Pump(80);
            canvas.Focus(NavigationMethod.Tab);
            var screen = tab.ScreenBuffer;
            var rows = screen.GetSnapshot(0).Rows;
            // A single red square enters history exactly three rows from the live view.
            // This is the only output; the inert terminal never echoes the input below.
            screen.FeedText("\u001b[41m \u001b[0m" + new string('\n', rows + 2) + "\u001b[2;3H\u001b[5 q");
            Pump(70);
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
            var width = (double)typeof(TerminalCanvas).GetField("_cellWidth", flags)!.GetValue(canvas)!;
            var height = (double)typeof(TerminalCanvas).GetField("_cellHeight", flags)!.GetValue(canvas)!;
            var dark = canvas.ActualThemeVariant == ThemeVariant.Dark;
            var red = dark ? new SKColor(248, 113, 113) : new SKColor(201, 42, 42);
            var bg = dark ? new SKColor(23, 23, 25) : new SKColor(252, 252, 252);
            Require(screen.ScrollbackCount == 3 && Sample() == (bg, true),
                "the live pane starts with a visible cursor and the red marker outside the viewport");

            var changes = 0;
            screen.Changed += () => changes++;
            window.MouseWheel(At(18, 18), new Vector(0, 1), default);
            Pump(60);
            Require(Sample() == (red, false), "one real detent shows history and hides the live cursor");
            window.KeyTextInput("x");
            Pump(60);
            Require(Sample() == (bg, true), "typing without echo immediately repaints the live terminal and cursor");
            Require(WaitFor(false) && WaitFor(true), "the live cursor resumes blinking without new terminal output");
            Require(changes == 0, "no echo, resize or new output could have forced the return to live output");

            bool WaitFor(bool on)
            {
                var elapsed = Stopwatch.StartNew();
                do
                {
                    using var stop = new CancellationTokenSource(TimeSpan.FromMilliseconds(36));
                    Dispatcher.UIThread.MainLoop(stop.Token);
                    Pump(8);
                    var (marker, cursor) = Sample();
                    Require(marker == bg, "the live viewport remains at the bottom");
                    if (cursor == on) return true;
                } while (elapsed.ElapsedMilliseconds < 2400);
                return false;
            }

            Point At(double x, double y) => canvas.TranslatePoint(new Point(x, y), window)
                ?? throw new InvalidOperationException("Detached cursor probe.");

            (SKColor Marker, bool Cursor) Sample()
            {
                Require(canvas.IsFocused && canvas.IsEffectivelyVisible && ReferenceEquals(canvas.Session, tab),
                    "the original inert terminal retains keyboard focus");
                // Read only the last presented window; don't call Render or invalidate from the test.
                using var frame = window.GetLastRenderedFrame()
                    ?? throw new InvalidOperationException("Missing live terminal frame.");
                using var data = new MemoryStream();
                frame.Save(data, PngBitmapEncoderOptions.Default);
                using var pixels = SKBitmap.Decode(data.ToArray())
                    ?? throw new InvalidOperationException("Invalid live terminal frame.");
                SKColor Probe(Point p) => pixels.GetPixel((int)(p.X * window.RenderScaling), (int)(p.Y * window.RenderScaling));
                var cursor = Probe(At(14 + 2 * width + 1, 10 + 1.5 * height));
                Require(cursor.Alpha == 255, "the cursor probe lies on the opaque terminal");
                return (Probe(At(14 + width / 2, 10 + height / 2)), cursor != bg);
            }
        }
        finally { window.Close(); }
    }
}
