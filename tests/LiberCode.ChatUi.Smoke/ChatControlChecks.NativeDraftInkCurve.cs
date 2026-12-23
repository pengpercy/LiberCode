using System.Reflection;
using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using LiberCode.Controls;
using SkiaSharp;

namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeDraftInkCurve()
    {
        const int width = 800, height = 480;
        const BindingFlags instance = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
        const BindingFlags statics = BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public;
        var type = typeof(ZoomImageCanvas).Assembly.GetType("LiberCode.Controls.DraftImageInk")!;
        using var ink = (IDisposable)Activator.CreateInstance(type, nonPublic: true)!;
        var start = type.GetMethod("Start", instance)!;
        var move = type.GetMethod("Move", instance)!;
        var end = type.GetMethod("End", instance)!;
        var draw = type.GetMethod("Draw", instance)!;
        var snapshot = type.GetMethod("Snapshot", instance)!;
        var encode = type.GetMethod("Encode", statics)!;
        var undo = type.GetMethod("UndoLastStroke", instance)!;
        var erase = type.GetMethod("Erase", instance)!;
        var color = new SKColor(239, 68, 68);
        var source = MakeSource();
        var sourceHash = System.Security.Cryptography.SHA256.HashData(source);
        // Frozen AnnotationStroke.test.ts:47 same 230 points, translated into
        // the visible source-pixel plane without changing their shape.
        var frozen = Enumerable.Range(0, 230).Select(index =>
            new Point(index * 3 + index * 7 % 11, 250 + index * 13 % 29 - index)).ToArray();
        // An isolated wide turn makes the actual quadratic vs old polyline
        // visible at integer samples far from antialiasing boundaries.
        Point[] bend = [new(50, 400), new(100, 300), new(150, 400)];
        Stroke(frozen);
        Stroke(bend);
        var raw = ReadRawPoints();
        Require(raw.Length == 2 && raw[0].SequenceEqual(frozen) && raw[1].SequenceEqual(bend),
            "native ink retains every frozen source point and the isolated diagnostic turn");

        using var visible = RenderActual();
        using var flattened = FlattenActual();
        Require(visible is { Width: width, Height: height } && flattened is { Width: width, Height: height },
            "actual native DrawingContext and PNG encoder both produce the synthetic 800x480 image");
        Require(Ink(visible.GetPixel(50, 400)) && Ink(flattened.GetPixel(50, 400)) &&
            Ink(visible.GetPixel(150, 400)) && Ink(flattened.GetPixel(150, 400)) &&
            White(visible.GetPixel(5, 470)) && White(flattened.GetPixel(5, 470)),
            "actual visible and flattened source retain both stroke endpoints and unrelated original pixels");
        var oldVisible = Ink(visible.GetPixel(100, 300)) && White(visible.GetPixel(94, 338));
        var oldFlattened = Ink(flattened.GetPixel(100, 300)) && White(flattened.GetPixel(94, 338));
        var curvedVisible = White(visible.GetPixel(100, 300)) && Ink(visible.GetPixel(94, 338));
        var curvedFlattened = White(flattened.GetPixel(100, 300)) && Ink(flattened.GetPixel(94, 338));

        Require((bool)undo.Invoke(ink, null)! && ReadRawPoints().Length == 1 &&
            ReadRawPoints()[0].SequenceEqual(frozen), "undo removes only the latest raw stroke");
        Stroke(bend);
        erase.Invoke(ink, [bend[0], 3d]);
        Require(ReadRawPoints().Length == 1 && ReadRawPoints()[0].SequenceEqual(frozen),
            "erasing at the actual shared curve endpoint removes only that stroke");
        using var after = FlattenActual();
        Require(White(after.GetPixel(50, 400)) &&
            System.Security.Cryptography.SHA256.HashData(source).SequenceEqual(sourceHash),
            "undo/erase and native flatten never mutate the original synthetic input");
        Console.WriteLine("native draft ink curve preflight: real native 230-point stroke retained, actual DrawingContext and flattened PNG, undo/erase endpoints and source immutability");
        if (oldVisible && oldFlattened)
            Console.WriteLine("native draft ink curve old outcome: visible and saved ink draw the old sharp polyline through the control point, not the midpoint quadratic");
        Require(curvedVisible && curvedFlattened,
            "native draft ink curve red: actual rendered and saved ink must follow the midpoint quadratic and preserve the same rounded turn");
        Console.WriteLine("native draft ink curve accepted: actual native rendering and flatten share the midpoint quadratic, raw points and undo/erase preserved");

        bool Ink(SKColor pixel) => Math.Abs(pixel.Red - color.Red) < 18 && Math.Abs(pixel.Green - color.Green) < 30 &&
            Math.Abs(pixel.Blue - color.Blue) < 30 && pixel.Alpha > 240;
        static bool White(SKColor pixel) => pixel.Red > 245 && pixel.Green > 245 && pixel.Blue > 245 && pixel.Alpha > 240;

        void Stroke(Point[] points)
        {
            start.Invoke(ink, [points[0]]);
            foreach (var point in points.Skip(1)) move.Invoke(ink, [point]);
            end.Invoke(ink, null);
        }

        Point[][] ReadRawPoints()
        {
            var model = snapshot.Invoke(ink, null)!;
            var marks = (Array)model.GetType().GetProperty("InOrder", instance)!.GetValue(model)!;
            return marks.Cast<object>().Select(mark =>
                (Point[])mark.GetType().GetProperty("Points", instance)!.GetValue(mark)!).ToArray();
        }

        SKBitmap RenderActual()
        {
            using var bitmap = new RenderTargetBitmap(new PixelSize(width, height), new Vector(96, 96));
            using (var context = bitmap.CreateDrawingContext())
            {
                context.DrawRectangle(Brushes.White, null, new Rect(0, 0, width, height));
                draw.Invoke(ink, [context]);
            }
            using var output = new MemoryStream();
            bitmap.Save(output, PngBitmapEncoderOptions.Default);
            return SKBitmap.Decode(output.ToArray()) ?? throw new InvalidOperationException("No actual native ink render pixels.");
        }

        SKBitmap FlattenActual()
        {
            var bytes = (byte[]?)encode.Invoke(null, [source, width, height, snapshot.Invoke(ink, null)!]);
            return bytes is not null ? SKBitmap.Decode(bytes) ?? throw new InvalidOperationException("Cannot decode actual flattened ink.") :
                throw new InvalidOperationException("The real draft ink encoder returned no PNG.");
        }

        static byte[] MakeSource()
        {
            using var image = new SKBitmap(width, height);
            image.Erase(SKColors.White);
            using var png = image.Encode(SKEncodedImageFormat.Png, 100);
            return png.ToArray();
        }
    }
}
