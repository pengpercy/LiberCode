using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using LiberCode.Controls;
using LiberCode.ViewModels;
using SkiaSharp;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    // Narrow frozen Ghostty core.test.ts:252 display-color subset. These are
    // output-only synthetic frames; they never run a shell or send terminal input.
    internal static void NativeTerminalProgramDisplayColors()
    {
        const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        using var first = new TerminalTab("display-color-first", "Inert color fixture", "");
        using var peer = new TerminalTab("display-color-peer", "Inert peer", "");
        var canvas = new TerminalCanvas { Session = first };
        var window = new Window { Width = 300, Height = 180, Content = canvas };
        var replies = 0;
        first.ScreenBuffer.ResponseRequested += _ => replies++;
        peer.ScreenBuffer.ResponseRequested += _ => replies++;
        const string cells = "\u001b[?25l\u001b[7m \u001b[0m \u001b[48;2;9;8;7m \u001b[0m";
        window.Show();
        try
        {
            window.Activate();
            WaitFor(() => window.IsActive && canvas.IsEffectivelyVisible && ReferenceEquals(canvas.Session, first),
                "the actual mounted terminal canvas owns the inert display buffer");
            first.ScreenBuffer.FeedText(cells);
            peer.ScreenBuffer.FeedText(cells);
            Pump(100);
            var before = Paint();
            Require(before.Inverse != before.Normal && before.Normal == before.Viewport && before.Explicit == new SKColor(9, 8, 7) &&
                before.Viewport.Alpha == 255 && NoTransport(first) && NoTransport(peer) && replies == 0,
                "actual old viewport presents a default, inverse, and independently explicit background cell");

            first.ScreenBuffer.FeedText("\u001b]10;rgb:11/22/33\a\u001b]11;rgb:44/55/66\a");
            var foreground = new SKColor(17, 34, 51);
            var background = new SKColor(68, 85, 102);
            var painted = (Inverse: foreground, Normal: background, Explicit: before.Explicit, Viewport: background);
            WaitFor(() => Paint() == painted,
                "native terminal program display colors red: already painted defaults must repaint after OSC 10/11");
            Require(NoTransport(first) && replies == 0, "validated display colors do not send input or query bytes");

            canvas.Session = peer;
            WaitFor(() => ReferenceEquals(canvas.Session, peer) && Paint() == before,
                "another mounted buffer does not inherit the first terminal's display overrides");
            canvas.Session = first;
            WaitFor(() => ReferenceEquals(canvas.Session, first) && Paint() == painted,
                "returning to the exact buffer restores its own program display");

            first.ScreenBuffer.FeedText("\u001b]110\u001b");
            Pump(80);
            Require(Paint() == painted, "a split reset does not affect pixels before its terminator");
            first.ScreenBuffer.FeedText("\\");
            WaitFor(() => Paint() == (before.Inverse, background, before.Explicit, background),
                "OSC 110 resets only the inherited foreground");
            first.ScreenBuffer.FeedText("\u001b]111\a");
            WaitFor(() => Paint() == before, "OSC 111 restores the prior themed viewport and normal cell");
            Require(NoTransport(first) && NoTransport(peer) && replies == 0, "all paint receipts remain inert");
        }
        finally { window.Close(); }

        (SKColor Inverse, SKColor Normal, SKColor Explicit, SKColor Viewport) Paint()
        {
            using var frame = window.CaptureRenderedFrame() ?? throw new InvalidOperationException("No native frame.");
            using var bytes = new MemoryStream();
            frame.Save(bytes, PngBitmapEncoderOptions.Default);
            using var pixels = SKBitmap.Decode(bytes.ToArray()) ?? throw new InvalidOperationException("Invalid native frame.");
            var width = (double)typeof(TerminalCanvas).GetField("_cellWidth", hidden)!.GetValue(canvas)!;
            var height = (double)typeof(TerminalCanvas).GetField("_cellHeight", hidden)!.GetValue(canvas)!;
            SKColor Cell(int c) => Sample(new Point(14 + (c + .5) * width, 10 + height / 2));
            return (Cell(0), Cell(1), Cell(2), Sample(new Point(3, 3)));

            SKColor Sample(Point point)
            {
                var at = canvas.TranslatePoint(point, window) ?? throw new InvalidOperationException("Detached canvas.");
                Require(window.InputHitTest(at) is Visual hit && (ReferenceEquals(hit, canvas) || canvas.IsVisualAncestorOf(hit)),
                    "each pixel sample belongs to the actual terminal canvas");
                return pixels.GetPixel((int)(at.X * window.RenderScaling), (int)(at.Y * window.RenderScaling));
            }
        }

        static bool NoTransport(TerminalTab tab) =>
            typeof(TerminalTab).GetField("_ptySession", hidden)!.GetValue(tab) is null &&
            typeof(TerminalTab).GetField("_session", hidden)!.GetValue(tab) is null;
    }
}
