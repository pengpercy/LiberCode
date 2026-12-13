using System.Text;
using LiberCode.Core.Preview;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class MarkdownSourceSearchTests
{
    [Fact]
    public void HitsReferToPhysicalSourceAndDoNotDependOnRealizedRows()
    {
        ReadOnlyMarkdownPreview[] rows = [new("a **Cue** and CUE\n", false), new("example\n", true), new("cue", true)];
        var result = MarkdownSourceSearch.Find(rows, "cue");
        Assert.Equal(new[] { (0, 4), (0, 14), (2, 0) }, result.Hits.Select(hit => (hit.Section, hit.Offset)).ToArray());
        Assert.Contains("**Cue**", result.Hits[0].Snippet);
        Assert.Equal("cue", result.Hits[2].Snippet);
        Assert.False(result.Truncated);
        Assert.Empty(MarkdownSourceSearch.Find(rows, "a cue").Hits);
    }

    [Fact]
    public void SplitOversizedLinesMatchOnceAcrossTheActualDecoderBoundary()
    {
        var original = new string('x', 4094) + "aaaaa\n";
        var rows = ReadOnlyMarkdownPreview.Decode(Encoding.UTF8.GetBytes(original), default)!;
        Assert.Equal(2, rows.Count);
        var hit = Assert.Single(MarkdownSourceSearch.Find(rows, "aaa").Hits);
        Assert.Equal((0, 4094), (hit.Section, hit.Offset));
        Assert.Contains("aaa", hit.Snippet);
    }

    [Fact]
    public void TheResultSignalsOnlyActualOverflow()
    {
        var full = new string('a', 512);
        var exact = MarkdownSourceSearch.Find([new(full, true)], "a");
        var more = MarkdownSourceSearch.Find([new(full, true), new("a", false)], "a");
        Assert.False(exact.Truncated);
        Assert.True(more.Truncated);
        Assert.Equal(512, more.Hits.Count);
        Assert.Equal(511, more.Hits[^1].Offset);
        Assert.All(more.Hits, hit => Assert.InRange(hit.Snippet.Length, 1, 59));
    }

    [Fact]
    public void InvalidOrOversizeQueriesAreNotSilentlyShortened()
    {
        var value = new string('x', 161);
        ReadOnlyMarkdownPreview[] rows = [new(value + "\n ", false)];
        foreach (var query in new[] { null, "", " ", "x\n", value })
            Assert.Empty(MarkdownSourceSearch.Find(rows, query).Hits);
        Assert.Single(MarkdownSourceSearch.Find(rows, value[..160]).Hits);
    }

    [Fact]
    public void SnippetDoesNotSplitSupplementaryCharacters()
    {
        var text = "😀" + new string('a', 23) + "Hit" + new string('b', 31) + "😀";
        Assert.Equal(text, Assert.Single(MarkdownSourceSearch.Find([new(text, true)], "hit").Hits).Snippet);
    }
}
