using System.Globalization;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Media;
using SkiaSharp;

namespace LiberCode.Controls;

internal sealed class DraftImageInk : IDisposable
{
    internal const int MaximumPixels = 16_777_216;
    internal const int MaximumAxis = 8192;
    private const int MaxStrokes = 128, MaxPoints = 8192;
    private const float Width = 4;
    private static readonly IBrush Brush = new SolidColorBrush(Color.FromRgb(239, 68, 68));
    private static readonly Pen Pen = new(Brush, Width, lineCap: PenLineCap.Round);
    private readonly List<Mark> _marks = [];
    private List<Point>? _active;
    private int _points, _strokeCount, _labelCount;

    internal bool HasStrokes => _strokeCount != 0;
    internal bool IsDrawing => _active is not null;
    internal abstract record MarkPixels;
    internal sealed record StrokePixels(Point[] Points) : MarkPixels;
    internal sealed record LabelPixels(int X, int Y, byte[] Png) : MarkPixels;
    internal sealed record Edits(MarkPixels[] InOrder);
    private abstract record Mark;
    private sealed record Stroke(List<Point> Points) : Mark;
    private sealed record Label(int X, int Y, RenderTargetBitmap Bitmap) : Mark, IDisposable
    {
        public void Dispose() => Bitmap.Dispose();
        internal Rect Bounds => new(new Point(X, Y), Bitmap.Size);
        internal LabelPixels Snapshot()
        {
            using var stream = new MemoryStream();
            Bitmap.Save(stream, PngBitmapEncoderOptions.Default);
            return new(X, Y, stream.ToArray());
        }
    }

    private Label? _liveLabel;
    internal const int MaximumLabelLength = 120;
    internal bool CanStartLabel => _labelCount < 16;
    internal bool HasMarks => _marks.Count != 0 || _liveLabel is not null;

    internal void UpdateLabel(Point anchor, string text, Color fill, Color outline, double fontSize, PixelSize image)
    {
        _liveLabel?.Dispose();
        _liveLabel = null;
        if (!CanStartLabel || string.IsNullOrWhiteSpace(text) || text.Length > MaximumLabelLength) return;
        var formatted = new FormattedText(text.Trim(), CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
            new Typeface(FontFamily.Default, weight: FontWeight.SemiBold), fontSize, Brushes.White);
        if (formatted.BuildGeometry(default) is not { } geometry) return;
        var strokeWidth = Math.Max(1, fontSize / 7);
        var glyphBounds = geometry.Bounds;
        if (glyphBounds.Width <= 0 || glyphBounds.Height <= 0) return;
        var bounds = glyphBounds.Inflate(strokeWidth / 2 + 1);
        var maxWidth = Math.Min(2048, image.Width);
        var maxHeight = Math.Min(128, image.Height);
        var scale = Math.Min(1, Math.Min(maxWidth / bounds.Width, maxHeight / bounds.Height));
        var width = (int)Math.Min(maxWidth, Math.Ceiling(bounds.Width * scale));
        var height = (int)Math.Min(maxHeight, Math.Ceiling(bounds.Height * scale));
        if (width < 1 || height < 1) return;
        var x = Math.Clamp((int)Math.Round(anchor.X), 0, image.Width - width);
        var y = Math.Clamp((int)Math.Round(anchor.Y), 0, image.Height - height);
        var bitmap = new RenderTargetBitmap(new PixelSize(width, height), new Vector(96, 96));
        try
        {
            using (var context = bitmap.CreateDrawingContext())
            using (context.PushTransform(Matrix.CreateTranslation(-bounds.X, -bounds.Y) * Matrix.CreateScale(scale, scale)))
            {
                context.DrawGeometry(null, new Pen(new SolidColorBrush(outline), strokeWidth, lineJoin: PenLineJoin.Round), geometry);
                context.DrawGeometry(new SolidColorBrush(fill), null, geometry);
            }
            _liveLabel = new(x, y, bitmap);
        }
        catch
        {
            bitmap.Dispose();
            throw;
        }
    }

    internal void FinishLabel(bool keep)
    {
        if (_liveLabel is not { } label) return;
        _liveLabel = null;
        if (!keep) { label.Dispose(); return; }
        _marks.Add(label);
        _labelCount++;
    }

    internal Edits Snapshot()
    {
        var marks = new List<MarkPixels>(_marks.Count + 1);
        foreach (var mark in _marks)
        {
            if (mark is Stroke stroke) marks.Add(new StrokePixels(stroke.Points.ToArray()));
            else if (mark is Label label) marks.Add(label.Snapshot());
        }
        if (_liveLabel is { } live) marks.Add(live.Snapshot());
        return new(marks.ToArray());
    }

    public void Dispose()
    {
        End();
        FinishLabel(keep: false);
        foreach (var mark in _marks)
            if (mark is Label label) label.Dispose();
        _marks.Clear();
        _strokeCount = _labelCount = _points = 0;
    }

    internal void Start(Point point)
    {
        if (_active is not null || _strokeCount >= MaxStrokes || _points >= MaxPoints) return;
        List<Point> points = [point];
        _marks.Add(new Stroke(points));
        _strokeCount++;
        _active = points;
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
        // The approved shortcut is pen-only; labels never consume its undo slot.
        for (var i = _marks.Count - 1; i >= 0; i--)
        {
            if (_marks[i] is not Stroke stroke) continue;
            RemoveStroke(i, stroke.Points);
            return true;
        }
        return false;
    }

    private void RemoveStroke(int index, List<Point> points)
    {
        if (ReferenceEquals(_active, points)) _active = null;
        _points -= points.Count;
        _strokeCount--;
        _marks.RemoveAt(index);
    }

    internal void Erase(Point point, double radius)
    {
        var r2 = radius * radius;
        // The topmost mark wins when text and ink overlap. A label's shaped text
        // bounds are its hit region, matching the source editor's label eraser.
        for (var i = _marks.Count - 1; i >= 0; i--)
        {
            if (_marks[i] is Label label)
            {
                if (!label.Bounds.Contains(point)) continue;
                _marks.RemoveAt(i);
                _labelCount--;
                label.Dispose();
                return;
            }
            if (_marks[i] is not Stroke { Points: var points }) continue;
            for (var j = 0; j < points.Count; j++)
            {
                if (DistanceSquared(point, points[Math.Max(0, j - 1)], points[j]) > r2) continue;
                RemoveStroke(i, points);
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
        foreach (var mark in _marks)
        {
            if (mark is Label label)
                canvas.DrawImage(label.Bitmap, label.Bounds);
            else if (mark is Stroke { Points: var stroke })
            {
                if (stroke.Count == 1) canvas.DrawEllipse(Brush, null, stroke[0], Width / 2, Width / 2);
                for (var i = 1; i < stroke.Count; i++) canvas.DrawLine(Pen, stroke[i - 1], stroke[i]);
            }
        }
        if (_liveLabel is { } live) canvas.DrawImage(live.Bitmap, live.Bounds);
    }

    // All coordinates are source pixels, not window DIPs. Only the draft's
    // immutable, byte-verified PNG can be passed here, never an original path.
    internal static byte[]? Encode(byte[] source, int width, int height, Edits edits)
    {
        if (width is <= 0 or > MaximumAxis || height is <= 0 or > MaximumAxis ||
            (long)width * height > MaximumPixels || edits.InOrder.Length == 0) return null;
        using var bitmap = SKBitmap.Decode(source);
        if (bitmap is null || bitmap.Width != width || bitmap.Height != height) return null;
        using var surface = SKSurface.Create(new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul));
        if (surface is null) return null;
        var canvas = surface.Canvas;
        canvas.Clear(SKColors.Transparent);
        using (var image = SKImage.FromBitmap(bitmap)) canvas.DrawImage(image, new SKRect(0, 0, width, height), new SKSamplingOptions(SKFilterMode.Nearest));
        using var pen = new SKPaint { Color = new(239, 68, 68), IsAntialias = true, StrokeWidth = Width, StrokeCap = SKStrokeCap.Round };
        foreach (var mark in edits.InOrder)
        {
            if (mark is StrokePixels { Points: var stroke })
            {
                if (stroke.Length == 1) canvas.DrawCircle((float)stroke[0].X, (float)stroke[0].Y, Width / 2, pen);
                for (var i = 1; i < stroke.Length; i++)
                    canvas.DrawLine((float)stroke[i - 1].X, (float)stroke[i - 1].Y, (float)stroke[i].X, (float)stroke[i].Y, pen);
            }
            else if (mark is LabelPixels label)
            {
                using var stamp = SKImage.FromEncodedData(label.Png);
                if (stamp is null) return null;
                canvas.DrawImage(stamp, new SKRect(label.X, label.Y, label.X + stamp.Width, label.Y + stamp.Height),
                    new SKSamplingOptions(SKFilterMode.Nearest));
            }
        }
        canvas.Flush();
        using var flattened = surface.Snapshot();
        using var png = flattened.Encode(SKEncodedImageFormat.Png, 100);
        return png is { Size: > 0 and <= 10 * 1024 * 1024 } ? png.ToArray() : null;
    }
}
