using LiberCode.Core.Preview;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class DraftInkStrokeGeometryTests
{
    private static InkPoint FrozenPoint(int i) => new(i * 3 + i * 7 % 11, 200 + i * 13 % 29 - i);

    [Fact]
    public void Frozen230PointCurveAndBoundsMatchCompleteRescanAtEveryAppend()
    {
        var geometry = new DraftInkStrokeGeometry();
        var raw = new List<InkPoint>();
        for (var i = 0; i < 230; i++)
        {
            var point = FrozenPoint(i);
            raw.Add(point);
            Assert.True(geometry.Append(point));
            var expected = new List<InkQuadratic>();
            for (var j = 1; j < raw.Count - 1; j++)
                expected.Add(new(raw[j], new((raw[j].X + raw[j + 1].X) / 2, (raw[j].Y + raw[j + 1].Y) / 2)));
            var chunks = geometry.Closed.Append(geometry.Tail).ToArray();
            Assert.Equal(raw[0], chunks[0].Start);
            Assert.Equal(expected, chunks.SelectMany(c => c.Curves).ToArray());
            for (var j = 1; j < chunks.Length; j++)
            {
                Assert.Null(chunks[j - 1].LineEnd);
                Assert.Equal(chunks[j - 1].Curves[^1].End, chunks[j].Start);
            }
            Assert.Equal(raw.Count > 1 ? raw[^1] : (InkPoint?)null, chunks[^1].LineEnd);
            Assert.Equal(new InkBounds(raw.Min(p => p.X) - 7, raw.Min(p => p.Y) - 7,
                raw.Max(p => p.X) + 7, raw.Max(p => p.Y) + 7), geometry.PaddedBounds(4));
        }
        Assert.Equal(2, geometry.Closed.Count);
        Assert.Equal(raw, geometry.Snapshot());
    }

    [Theory]
    [InlineData(1, 0, 0)]
    [InlineData(2, 0, 0)]
    [InlineData(101, 0, 99)]
    [InlineData(102, 1, 0)]
    [InlineData(201, 1, 99)]
    [InlineData(202, 2, 0)]
    [InlineData(230, 2, 28)]
    public void ChunkBoundaryAndOpenTailAreExact(int count, int closed, int tail)
    {
        var geometry = new DraftInkStrokeGeometry();
        for (var i = 0; i < count; i++) Assert.True(geometry.Append(FrozenPoint(i)));
        Assert.Equal(closed, geometry.Closed.Count);
        Assert.All(geometry.Closed, c => Assert.Equal(100, c.Curves.Count));
        Assert.Equal(tail, geometry.Tail.Curves.Count);
        Assert.Equal(count > 1 ? FrozenPoint(count - 1) : (InkPoint?)null, geometry.Tail.LineEnd);
        var prior = geometry.Closed.ToArray();
        var snapshot = geometry.Snapshot();
        var oldTail = geometry.Tail;
        Assert.Same(oldTail, geometry.Tail);
        Assert.True(geometry.Append(FrozenPoint(count)));
        for (var i = 0; i < prior.Length; i++) Assert.Same(prior[i], geometry.Closed[i]);
        Assert.Equal(Enumerable.Range(0, count).Select(FrozenPoint), snapshot);
        Assert.NotSame(oldTail, geometry.Tail);
    }

    [Fact]
    public void ImmutableRawSnapshotReplaysSameGeometryForFlatten()
    {
        var live = new DraftInkStrokeGeometry();
        foreach (var p in Enumerable.Range(0, 230).Select(FrozenPoint)) Assert.True(live.Append(p));
        var raw = live.Snapshot();
        Assert.True(live.Append(FrozenPoint(230)));
        var flatten = new DraftInkStrokeGeometry();
        foreach (var p in raw) Assert.True(flatten.Append(p));
        Assert.Equal(230, flatten.PointCount);
        Assert.Equal(live.Closed.SelectMany(c => c.Curves), flatten.Closed.SelectMany(c => c.Curves));
        Assert.Equal(FrozenPoint(229), flatten.Tail.LineEnd);
        Assert.Equal(FrozenPoint(230), live.Tail.LineEnd);
    }

    [Fact]
    public void BoundAndNonFiniteInputRejectWithoutChangingGeometry()
    {
        var geometry = new DraftInkStrokeGeometry();
        for (var i = 0; i < DraftInkStrokeGeometry.MaximumPoints; i++) Assert.True(geometry.Append(new(i, 0)));
        var tail = geometry.Tail;
        Assert.False(geometry.Append(new(0, 0)));
        Assert.Same(tail, geometry.Tail);
        Assert.Equal(8192, geometry.PointCount);
        var invalid = new DraftInkStrokeGeometry();
        Assert.False(invalid.Append(new(double.NaN, 0)));
        Assert.False(invalid.Append(new(0, double.PositiveInfinity)));
        Assert.False(invalid.Append(new(8193, 0)));
        Assert.Equal(0, invalid.PointCount);
    }

    [Fact]
    public void CurvedHitUsesPaintedCurveNotControlVertex()
    {
        var geometry = new DraftInkStrokeGeometry();
        Assert.True(geometry.Append(new(8, 50)));
        Assert.True(geometry.Append(new(32, 8)));
        Assert.True(geometry.Append(new(56, 50)));
        Assert.True(geometry.Hit(new(29, 24), 1));
        Assert.False(geometry.Hit(new(32, 8), 6));
        Assert.True(geometry.Hit(new(56, 62), 12));
        Assert.False(geometry.Hit(new(56, 63), 12));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TwoPointAndDotGeometryRetainExpectedRawCoordinates(bool second)
    {
        var geometry = new DraftInkStrokeGeometry();
        Assert.True(geometry.Append(new(0, 0)));
        if (second) Assert.True(geometry.Append(new(8, 0)));
        Assert.Empty(geometry.Closed);
        Assert.Empty(geometry.Tail.Curves);
        Assert.Equal(second ? new InkPoint(8, 0) : (InkPoint?)null, geometry.Tail.LineEnd);
        Assert.True(geometry.Hit(new(4, 0), second ? 0 : 4));
        Assert.False(geometry.Hit(new(4, 1), second ? 0 : 4));
    }
}
