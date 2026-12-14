using LiberCode.Core.Preview;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class VisibleFileContentsTests
{
    [Fact]
    public void FrozenWholeWordCoordinatesAreUtf16AndCaseInsensitive()
    {
        var source = "export const square = 4;\nexport const Square = 16;\nexport const squareSize = 8;\n";
        var rows = PreviewTextDecoder.SplitSourceLines(source)
            .Select((line, index) => (Number: index + 1, Matches: VisibleFileContents.FindWholeWords(line, "Square", out _)))
            .Where(row => row.Matches.Count > 0).ToArray();
        Assert.Equal(new[] { 1, 2 }, rows.Select(row => row.Number));
        Assert.All(rows, row => Assert.Equal(new FileWordRange(13, 19), Assert.Single(row.Matches)));
    }

    [Fact]
    public void MultipleLiteralMatchesAndSurrogatePairsRetainExactSpans()
    {
        var matches = VisibleFileContents.FindWholeWords("👋 Square/SQUARE! _square 𐐀Square Square8 square\u0301", "square", out var clipped);
        Assert.False(clipped);
        Assert.Equal(new[] { new FileWordRange(3, 9), new FileWordRange(10, 16) }, matches);
        Assert.Equal(new FileWordRange(1, 4), Assert.Single(VisibleFileContents.FindWholeWords(" a.b axb", "a.b", out _)));
    }

    [Fact]
    public void AFullLineIsNotReportedAsTruncatedUnlessAnotherWordActuallyMatches()
    {
        var line = string.Concat(Enumerable.Repeat("x ", VisibleFileContents.MaximumRanges));
        Assert.Equal(VisibleFileContents.MaximumRanges, VisibleFileContents.FindWholeWords(line + "xyz", "x", out var full).Count);
        Assert.False(full);
        Assert.Equal(VisibleFileContents.MaximumRanges, VisibleFileContents.FindWholeWords(line + "x", "x", out var clipped).Count);
        Assert.True(clipped);
        Assert.Empty(VisibleFileContents.FindWholeWords(line, "", out _));
    }

    [Fact]
    public void InvalidRegexMatchesTheOriginalTextWithoutWordBoundaries()
    {
        const string line = "call(Foo(bar));";
        Assert.Empty(VisibleFileContents.FindWholeWords(line, "foo(", out _));
        var pattern = new VisibleFilePattern("foo(");
        Assert.True(pattern.IsLiteralFallback);
        Assert.Equal(new FileWordRange(5, 9), Assert.Single(pattern.Find(line, out var clipped)));
        Assert.False(clipped);
        Assert.Empty(pattern.Find("call(FooXbar);", out _));
    }

    [Fact]
    public void RealRegexReturnsOrderedUtf16SpansButNeverEmptyTargets()
    {
        var pattern = new VisibleFilePattern("fo+");
        Assert.False(pattern.IsLiteralFallback);
        Assert.Equal(new[] { new FileWordRange(3, 6), new FileWordRange(7, 11) },
            pattern.Find("👋 Foo/FOOO", out var clipped));
        Assert.False(clipped);
        var empty = new VisibleFilePattern("^|$");
        Assert.Empty(empty.Find("abc", out _));
        Assert.Empty(empty.Find("", out _));
    }

    [Fact]
    public void BothPatternPathsClipOnlyAtTheFirstExcessMatch()
    {
        foreach (var query in new[] { @"x\(", "x(" })
        {
            var pattern = new VisibleFilePattern(query);
            var full = string.Concat(Enumerable.Repeat("X(", VisibleFileContents.MaximumRanges));
            Assert.Equal(VisibleFileContents.MaximumRanges, pattern.Find(full, out var clipped).Count);
            Assert.False(clipped);
            Assert.Equal(VisibleFileContents.MaximumRanges, pattern.Find(full + "x(", out clipped).Count);
            Assert.True(clipped);
        }
    }

    [Fact]
    public void UnsupportedOrUnboundedPatternsCannotReachABacktrackingEngine()
    {
        Assert.Throws<NotSupportedException>(() => new VisibleFilePattern("(?=foo)"));
        Assert.Throws<NotSupportedException>(() => new VisibleFilePattern(@"(foo)\1"));
        Assert.Throws<ArgumentException>(() => new VisibleFilePattern(new string('x', VisibleFileContents.MaximumWordLength + 1)));
        Assert.Throws<ArgumentException>(() => new VisibleFilePattern("foo\nbar"));
    }

    [Fact]
    public void CancellationIsObservedBeforeRegexOrLiteralSearch()
    {
        var cancelled = new CancellationToken(canceled: true);
        foreach (var query in new[] { "fo+", "foo(" })
        {
            var pattern = new VisibleFilePattern(query);
            Assert.Throws<OperationCanceledException>(() => pattern.Find("call(Foo(bar));", out _, cancelled));
        }
    }

    [Fact]
    public void RegexOptionsApplyBeforeResultLimitAndToLiteralFallback()
    {
        var exact = new VisibleFilePattern("get[U]ser", wholeWord: true, matchCase: true);
        var line = string.Concat(Enumerable.Repeat("getUserName ", 110)) + "getUser getuser égetUser";
        Assert.Equal([new FileWordRange(1320, 1327)], exact.Find(line, out var clipped));
        Assert.False(clipped);
        var fallback = new VisibleFilePattern("getUser(", wholeWord: true, matchCase: true);
        Assert.True(fallback.IsLiteralFallback);
        Assert.Equal([new FileWordRange(24, 32)], fallback.Find("getUser(Name getuser( ) getUser( ", out clipped));
        Assert.False(clipped);
    }
}
