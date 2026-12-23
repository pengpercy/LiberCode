namespace LiberCode.Core.Preview;

public readonly record struct InkPoint(double X, double Y);
public readonly record struct InkQuadratic(InkPoint Control, InkPoint End);
public readonly record struct InkBounds(double Left, double Top, double Right, double Bottom)
{
    public InkBounds Expand(double padding) =>
        new(Left - padding, Top - padding, Right + padding, Bottom + padding);
    public bool Contains(InkPoint p) =>
        p.X >= Left && p.X <= Right && p.Y >= Top && p.Y <= Bottom;
}

/// <summary>Incremental midpoint curves. Completed chunks cannot change when the tail grows.</summary>
public sealed class DraftInkStrokeGeometry
{
    public const int SegmentsPerChunk = 100;
    public const int MaximumPoints = 8192;
    // Source pixel coordinates; bound arithmetic even for malformed internal snapshots.
    private const double MaximumCoordinate = 8192;
    private readonly List<InkPoint> _points = [];
    private readonly List<Chunk> _closed = [];
    private readonly List<InkQuadratic> _active = [];
    private InkPoint _start;
    private InkBounds _bounds;
    private Chunk? _tail;

    public sealed record Chunk(InkPoint Start, IReadOnlyList<InkQuadratic> Curves, InkPoint? LineEnd);
    public int PointCount => _points.Count;
    public InkPoint Last => _points[^1];
    public InkPoint[] Snapshot() => _points.ToArray();
    public IReadOnlyList<Chunk> Closed => _closed.AsReadOnly();
    public InkBounds PaddedBounds(double width) => _bounds.Expand(width + 3);
    public Chunk Tail => _tail ??= new(_start, Array.AsReadOnly(_active.ToArray()),
        _points.Count > 1 ? Last : null);

    public bool Append(InkPoint point)
    {
        if (_points.Count >= MaximumPoints || !Valid(point)) return false;
        if (_points.Count == 0)
        {
            _start = point;
            _bounds = new(point.X, point.Y, point.X, point.Y);
        }
        else
        {
            _bounds = new(Math.Min(_bounds.Left, point.X), Math.Min(_bounds.Top, point.Y),
                Math.Max(_bounds.Right, point.X), Math.Max(_bounds.Bottom, point.Y));
            if (_points.Count > 1)
            {
                var midpoint = Midpoint(Last, point);
                _active.Add(new(Last, midpoint));
                if (_active.Count == SegmentsPerChunk)
                {
                    _closed.Add(new(_start, Array.AsReadOnly(_active.ToArray()), null));
                    _start = midpoint;
                    _active.Clear();
                }
            }
        }
        _points.Add(point);
        _tail = null;
        return true;
    }

    public bool Hit(InkPoint point, double radius)
    {
        if (_points.Count == 0 || !Valid(point) || !double.IsFinite(radius) || radius < 0 ||
            !_bounds.Expand(radius).Contains(point)) return false;
        var r2 = radius * radius;
        if (_points.Count == 1) return DistanceSquared(point, Last, Last) <= r2;
        foreach (var chunk in _closed)
            if (HitChunk(chunk, point, r2)) return true;
        return HitChunk(Tail, point, r2);
    }

    private static bool HitChunk(Chunk chunk, InkPoint point, double r2)
    {
        var start = chunk.Start;
        foreach (var curve in chunk.Curves)
        {
            if (HitCurve(point, start, curve.Control, curve.End, r2, 0)) return true;
            start = curve.End;
        }
        return chunk.LineEnd is { } end && DistanceSquared(point, start, end) <= r2;
    }

    private static bool HitCurve(InkPoint p, InkPoint a, InkPoint control, InkPoint b, double r2, int depth)
    {
        // Control polygon encloses the curve. Subdivide until the maximum
        // deviation from its chord is at most 1/8 source pixel.
        var radius = Math.Sqrt(r2);
        if (p.X < Math.Min(a.X, Math.Min(control.X, b.X)) - radius ||
            p.X > Math.Max(a.X, Math.Max(control.X, b.X)) + radius ||
            p.Y < Math.Min(a.Y, Math.Min(control.Y, b.Y)) - radius ||
            p.Y > Math.Max(a.Y, Math.Max(control.Y, b.Y)) + radius) return false;
        if (depth >= 12 || DistanceSquared(control, a, b) <= 0.0625)
            return DistanceSquared(p, a, b) <= r2;
        var ac = Midpoint(a, control);
        var cb = Midpoint(control, b);
        var center = Midpoint(ac, cb);
        return HitCurve(p, a, ac, center, r2, depth + 1) ||
            HitCurve(p, center, cb, b, r2, depth + 1);
    }

    public static double DistanceSquared(InkPoint p, InkPoint a, InkPoint b)
    {
        var dx = b.X - a.X;
        var dy = b.Y - a.Y;
        var squared = dx * dx + dy * dy;
        var t = squared == 0 ? 0 : Math.Clamp(((p.X - a.X) * dx + (p.Y - a.Y) * dy) / squared, 0, 1);
        var x = p.X - a.X - t * dx;
        var y = p.Y - a.Y - t * dy;
        return x * x + y * y;
    }

    private static InkPoint Midpoint(InkPoint a, InkPoint b) => new((a.X + b.X) / 2, (a.Y + b.Y) / 2);
    private static bool Valid(InkPoint p) => double.IsFinite(p.X) && double.IsFinite(p.Y) &&
        Math.Abs(p.X) <= MaximumCoordinate && Math.Abs(p.Y) <= MaximumCoordinate;
}
