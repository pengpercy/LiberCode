using LiberCode.Core.Orchestration;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3SearchResultLiteralFindTests
{
    [Theory]
    [InlineData("Le Cafe\u0301 ouvert", "le cafe", "Le Cafe\u0301")]
    [InlineData("Le Cafe\u0301 ouvert", "\"le cafe\"", "Le Cafe\u0301")]
    [InlineData("Le Café ouvert", "le cafe", "Le Café")]
    [InlineData("Le café est ouvert", "cafe ouvert", "ouvert")]
    public void LiteralFindUsesTheMatchedSpellingFromTheExcerpt(string excerpt, string query, string expected)
    {
        var literal = ThreadSearchQuery.FindQueryForMessageMatch(excerpt, query);
        Assert.Equal(expected, literal);
        Assert.Single(ThreadFind.Occurrences(excerpt, literal));
        Assert.Empty(ThreadFind.Occurrences("le cafeteria", literal));
    }
}
