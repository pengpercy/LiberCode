using System.Globalization;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Media;
using SkiaSharp;
using LiberCode.Core.Preview;

namespace LiberCode.Controls;

internal sealed class DraftImageInk : IDisposable
{
    internal const int MaximumPixels = 16_777_216;
    internal const int MaximumAxis = 8192;
    private const int MaxStrokes = 128, MaxPoints = 8192;
    private const float Width = 4;
    private static readonly IBrush Brush = new SolidColorBrush(Color.FromRgb(239, 68, 68));
    private static readonly Pen Pen = new(Brush, Width, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);
    private readonly List<Mark> _marks = [];
    private Stroke? _active;
    private int _points, _strokeCount, _labelCount;

    internal bool HasStrokes => _strokeCount != 0;
    internal bool IsDrawing => _active is not null;
    internal abstract record MarkPixels;
    internal sealed record StrokePixels(Point[] Points) : MarkPixels;
    internal sealed record LabelPixels(int X, int Y, byte[] Png) : MarkPixels;
    internal sealed record Edits(MarkPixels[] InOrder);
    private abstract record Mark;
    private sealed record Stroke(DraftInkStrokeGeometry Curve) : Mark
    {
        private readonly List<StreamGeometry> _closed = [];
        private DraftInkStrokeGeometry.Chunk? _tailSource;
        private StreamGeometry? _tail;

        internal void Draw(DrawingContext canvas)
        {
            if (Curve.PointCount == 1)
            {
                canvas.DrawEllipse(Brush, null, ToPoint(Curve.Last), Width / 2, Width / 2);
                return;
            }
            var closed = Curve.Closed;
            while (_closed.Count < closed.Count)
                _closed.Add(BuildGeometry(closed[_closed.Count]));
            foreach (var geometry in _closed)
                canvas.DrawGeometry(null, Pen, geometry);
            var tail = Curve.Tail;
            if (!ReferenceEquals(_tailSource, tail))
            {
                _tailSource = tail;
                _tail = BuildGeometry(tail);
            }
            canvas.DrawGeometry(null, Pen, _tail!);
        }

        private static StreamGeometry BuildGeometry(DraftInkStrokeGeometry.Chunk chunk)
        {
            var geometry = new StreamGeometry();
            using var path = geometry.Open();
            path.BeginFigure(ToPoint(chunk.Start), false);
            foreach (var curve in chunk.Curves)
                path.QuadraticBezierTo(ToPoint(curve.Control), ToPoint(curve.End));
            if (chunk.LineEnd is { } end) path.LineTo(ToPoint(end));
            path.EndFigure(false);
            return geometry;
        }
    }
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
            if (mark is Stroke stroke) marks.Add(new StrokePixels(stroke.Curve.Snapshot().Select(ToPoint).ToArray()));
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
        var curve = new DraftInkStrokeGeometry();
        if (!curve.Append(ToInk(point))) return;
        _active = new Stroke(curve);
        _marks.Add(_active);
        _strokeCount++;
        _points++;
    }

    internal void Move(Point point)
    {
        if (_active is not { } active || _points >= MaxPoints ||
            DraftInkStrokeGeometry.DistanceSquared(ToInk(point), active.Curve.Last, active.Curve.Last) < 0.0625 ||
            !active.Curve.Append(ToInk(point))) return;
        _points++;
    }

    internal void End() => _active = null;

    internal bool UndoLastStroke()
    {
        // The approved shortcut is pen-only; labels never consume its undo slot.
        for (var i = _marks.Count - 1; i >= 0; i--)
        {
            if (_marks[i] is not Stroke stroke) continue;
            RemoveStroke(i, stroke);
            return true;
        }
        return false;
    }

    private void RemoveStroke(int index, Stroke stroke)
    {
        if (ReferenceEquals(_active, stroke)) _active = null;
        _points -= stroke.Curve.PointCount;
        _strokeCount--;
        _marks.RemoveAt(index);
    }

    internal void Erase(Point point, double radius)
    {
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
            if (_marks[i] is not Stroke stroke || !stroke.Curve.Hit(ToInk(point), radius)) continue;
            RemoveStroke(i, stroke);
            return;
        }
    }

    private static InkPoint ToInk(Point p) => new(p.X, p.Y);
    private static Point ToPoint(InkPoint p) => new(p.X, p.Y);

    internal void Draw(DrawingContext canvas)
    {
        foreach (var mark in _marks)
        {
            if (mark is Label label)
                canvas.DrawImage(label.Bitmap, label.Bounds);
            else if (mark is Stroke stroke)
                stroke.Draw(canvas);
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
        using var pen = new SKPaint { Color = new(239, 68, 68), IsAntialias = true, StrokeWidth = Width, StrokeCap = SKStrokeCap.Round, StrokeJoin = SKStrokeJoin.Round, Style = SKPaintStyle.Stroke };
        using var dot = new SKPaint { Color = pen.Color, IsAntialias = true };
        foreach (var mark in edits.InOrder)
        {
            if (mark is StrokePixels { Points: var stroke })
            {
                var curve = new DraftInkStrokeGeometry();
                foreach (var point in stroke)
                    if (!curve.Append(ToInk(point))) return null;
                if (curve.PointCount == 0) return null;
                if (curve.PointCount == 1)
                    canvas.DrawCircle((float)curve.Last.X, (float)curve.Last.Y, Width / 2, dot);
                else
                {
                    foreach (var chunk in curve.Closed) DrawChunk(chunk);
                    DrawChunk(curve.Tail);
                }

                void DrawChunk(DraftInkStrokeGeometry.Chunk chunk)
                {
                    using var path = new SKPath();
                    path.MoveTo((float)chunk.Start.X, (float)chunk.Start.Y);
                    foreach (var segment in chunk.Curves)
                        path.QuadTo((float)segment.Control.X, (float)segment.Control.Y,
                            (float)segment.End.X, (float)segment.End.Y);
                    if (chunk.LineEnd is { } end) path.LineTo((float)end.X, (float)end.Y);
                    canvas.DrawPath(path, pen);
                }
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
