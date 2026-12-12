using LiberCode.Core.Preview;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class RenderedMarkdownMatchTests
{
    [Fact]
    public void RecountMovesForwardWhenTheRowLosesItsHitAndWrapsWhenRemoved()
    {
        var middle = new RenderedMarkdownMatch(1, 0, 1, 3);
        Assert.Equal(new RenderedMarkdownMatch(2, 0, 1, 2), RenderedMarkdownMatch.Resolve([1, 0, 1], middle));
        Assert.Equal(new RenderedMarkdownMatch(0, 0, 0, 1), RenderedMarkdownMatch.Resolve([1], middle));
        Assert.Equal(new RenderedMarkdownMatch(0, 0, 0, 2), RenderedMarkdownMatch.Resolve([2, 0, 0], middle));
        Assert.Null(RenderedMarkdownMatch.Resolve([0, 0], middle));
        Assert.Null(RenderedMarkdownMatch.Resolve([], middle));
    }

    [Fact]
    public void RecountPreservesTheOccurrenceWithinTheRowNotItsGlobalNumber()
    {
        var active = new RenderedMarkdownMatch(1, 2, 3, 5);
        Assert.Equal(new RenderedMarkdownMatch(1, 2, 8, 10), RenderedMarkdownMatch.Resolve([6, 3, 1], active));
        Assert.Equal(new RenderedMarkdownMatch(1, 1, 1, 3), RenderedMarkdownMatch.Resolve([0, 2, 1], active));
    }

    [Fact]
    public void StepsAcrossSparseRowsAndWrapsBothWays()
    {
        int[] counts = [2, 0, 3000];
        var first = new RenderedMarkdownMatch(0, 0, 0, 3002);
        var second = new RenderedMarkdownMatch(0, 1, 1, 3002);
        var last = new RenderedMarkdownMatch(2, 2999, 3001, 3002);
        Assert.Equal(first, RenderedMarkdownMatch.Resolve(counts, null));
        Assert.Equal(new RenderedMarkdownMatch(2, 0, 2, 3002), RenderedMarkdownMatch.Resolve(counts, second, 1));
        Assert.Equal(first, RenderedMarkdownMatch.Resolve(counts, second, -1));
        Assert.Equal(last, RenderedMarkdownMatch.Resolve(counts, first, -1));
        Assert.Equal(first, RenderedMarkdownMatch.Resolve(counts, last, 1));
    }
}
