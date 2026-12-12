using LiberCode.Core.Orchestration;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class MarkdownCodeCacheTests
{
    [Fact]
    public void PromotesOnGetAndEvictsLeastRecentlyUsed()
    {
        var cache = new WeightedLruCache<string, string>(2, 1_000);
        cache.Set("a", "A", 10);
        cache.Set("b", "B", 10);
        Assert.Equal("A", cache.Get("a"));
        cache.Set("c", "C", 10);
        Assert.Equal("A", cache.Get("a"));
        Assert.Null(cache.Get("b"));
        Assert.Equal("C", cache.Get("c"));
    }

    [Fact]
    public void EvictsByAggregateMemoryBudget()
    {
        var cache = new WeightedLruCache<string, string>(10, 25);
        cache.Set("a", "A", 10);
        cache.Set("b", "B", 10);
        cache.Set("c", "C", 10);
        Assert.Null(cache.Get("a"));
        Assert.Equal("B", cache.Get("b"));
        Assert.Equal("C", cache.Get("c"));
    }

    [Fact]
    public void ReplacementsReturnTheirWeightAndOversizedValuesNeverDisplaceGoodEntries()
    {
        var cache = new WeightedLruCache<string, string>(10, 25);
        cache.Set("a", "A", 20);
        cache.Set("a", "A2", 5);
        cache.Set("b", "B", 20);
        cache.Set("b", "oversized", 26);
        Assert.Equal("A2", cache.Get("a"));
        Assert.Equal("B", cache.Get("b"));
    }

    [Fact]
    public void HighlightCacheSharesOnlyReadOnlyOffsetsForTheSameLanguageAndExactSource()
    {
        const string code = "const number = 42;";
        var spans = MarkdownCodeHighlight.Tokenize("JS", code);
        var list = Assert.IsAssignableFrom<IList<MarkdownCodeSpan>>(spans);
        Assert.Throws<NotSupportedException>(() => list[0] = default);
        Assert.Same(spans, MarkdownCodeHighlight.Tokenize("js", new string(code.ToCharArray())));
        Assert.NotSame(spans, MarkdownCodeHighlight.Tokenize("python", code));
        Assert.NotSame(spans, MarkdownCodeHighlight.Tokenize("js", "const number = 43;"));
        Assert.Contains(spans, token => token.Tone == MarkdownCodeTone.Keyword && token.Start == 0);
    }
}
