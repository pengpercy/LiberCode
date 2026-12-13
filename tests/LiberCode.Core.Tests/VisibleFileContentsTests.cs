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
}
