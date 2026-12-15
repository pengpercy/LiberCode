using Avalonia;
using Avalonia.Media;
using SkiaSharp;

namespace LiberCode.Controls;

internal sealed class DraftImageInk
{
    internal const int MaximumPixels = 16_777_216;
    internal const int MaximumAxis = 8192;
    private const int MaxStrokes = 128, MaxPoints = 8192;
    private const float Width = 4;
    private static readonly IBrush Brush = new SolidColorBrush(Color.FromRgb(239, 68, 68));
    private static readonly Pen Pen = new(Brush, Width, lineCap: PenLineCap.Round);
    private readonly List<List<Point>> _strokes = [];
    private List<Point>? _active;
    private int _points;

    internal bool HasStrokes => _strokes.Count > 0;
    internal bool IsDrawing => _active is not null;
    internal Point[][] Snapshot() => _strokes.Select(stroke => stroke.ToArray()).ToArray();

    internal void Start(Point point)
    {
        if (_active is not null || _strokes.Count >= MaxStrokes || _points >= MaxPoints) return;
        List<Point> stroke = [point];
        _strokes.Add(stroke);
        _active = stroke;
        _points++;
    }

    internal void Move(Point point)
    {
        if (_active is not { } active || _points >= MaxPoints ||
            DistanceSquared(point, active[^1], active[^1]) < 0.0625) return;
        active.Add(point);
        _points++;
    }

    internal void End() => _active = null;

    internal bool UndoLastStroke()
    {
        if (_strokes.Count == 0) return false;
        RemoveStroke(_strokes.Count - 1);
        return true;
    }

    private void RemoveStroke(int index)
    {
        var stroke = _strokes[index];
        if (ReferenceEquals(_active, stroke)) _active = null;
        _points -= stroke.Count;
        _strokes.RemoveAt(index);
    }

    internal void Erase(Point point, double radius)
    {
        var r2 = radius * radius;
        for (var i = _strokes.Count - 1; i >= 0; i--)
        {
            var points = _strokes[i];
            for (var j = 0; j < points.Count; j++)
            {
                if (DistanceSquared(point, points[Math.Max(0, j - 1)], points[j]) > r2) continue;
                RemoveStroke(i);
                return;
            }
        }
    }

    private static double DistanceSquared(Point point, Point a, Point b)
    {
        var dx = b.X - a.X;
        var dy = b.Y - a.Y;
        var squared = dx * dx + dy * dy;
        var t = squared == 0 ? 0 : Math.Clamp(((point.X - a.X) * dx + (point.Y - a.Y) * dy) / squared, 0, 1);
        var x = point.X - a.X - t * dx;
        var y = point.Y - a.Y - t * dy;
        return x * x + y * y;
    }

    internal void Draw(DrawingContext canvas)
    {
        foreach (var stroke in _strokes)
        {
            if (stroke.Count == 1) canvas.DrawEllipse(Brush, null, stroke[0], Width / 2, Width / 2);
            for (var i = 1; i < stroke.Count; i++) canvas.DrawLine(Pen, stroke[i - 1], stroke[i]);
        }
    }

    // All coordinates are source pixels, not window DIPs. Only the draft's
    // immutable, byte-verified PNG can be passed here, never an original path.
    internal static byte[]? Encode(byte[] source, int width, int height, Point[][] strokes)
    {
        if (width is <= 0 or > MaximumAxis || height is <= 0 or > MaximumAxis ||
            (long)width * height > MaximumPixels || strokes.Length == 0) return null;
        using var bitmap = SKBitmap.Decode(source);
        if (bitmap is null || bitmap.Width != width || bitmap.Height != height) return null;
        using var surface = SKSurface.Create(new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul));
        if (surface is null) return null;
        var canvas = surface.Canvas;
        canvas.Clear(SKColors.Transparent);
        using (var image = SKImage.FromBitmap(bitmap)) canvas.DrawImage(image, new SKRect(0, 0, width, height), new SKSamplingOptions(SKFilterMode.Nearest));
        using var pen = new SKPaint { Color = new(239, 68, 68), IsAntialias = true, StrokeWidth = Width, StrokeCap = SKStrokeCap.Round };
        foreach (var stroke in strokes)
        {
            if (stroke.Length == 1) canvas.DrawCircle((float)stroke[0].X, (float)stroke[0].Y, Width / 2, pen);
            for (var i = 1; i < stroke.Length; i++)
                canvas.DrawLine((float)stroke[i - 1].X, (float)stroke[i - 1].Y, (float)stroke[i].X, (float)stroke[i].Y, pen);
        }
        canvas.Flush();
        using var flattened = surface.Snapshot();
        using var png = flattened.Encode(SKEncodedImageFormat.Png, 100);
        return png is { Size: > 0 and <= 10 * 1024 * 1024 } ? png.ToArray() : null;
    }
}
