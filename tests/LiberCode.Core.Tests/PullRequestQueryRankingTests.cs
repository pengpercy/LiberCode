using LiberCode.Core.Integrations;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class PullRequestQueryRankingTests
{
    private static PullRequestDetail Item(int number, string title, int month) =>
        new(number, title, "OPEN", $"https://github.com/pingdotgg/t3code/pull/{number}", "pingdotgg/t3code",
            $"feat/branch-{number}", "main", "octocat", 1, 0, 1, "", new DateTimeOffset(2026, month, 1, 0, 0, 0, TimeSpan.Zero));

    [Fact] // Frozen pullRequestList.logic.test.ts:118–131. The ranker receives both entries directly.
    public void OlderTitleMatchOutranksRecentMentionWithoutDroppingIt()
    {
        var titled = Item(1, "Add the welcome wizard", 7);
        var mentioned = Item(2, "Unrelated work", 8);
        var source = new[] { mentioned, titled };
        var query = new PullRequestListQuery("welcome wizard");
        Assert.False(query.Matches(mentioned));
        var ranked = query.RankMatches(source, row => row);
        Assert.Equal([1, 2], ranked.Select(row => row.Number));
        Assert.Same(titled, ranked[0]);
        Assert.Same(mentioned, ranked[1]);
        Assert.Equal([2, 1], source.Select(row => row.Number));
    }

    [Fact]
    public void EqualRelevanceUsesRecencyThenStableInputOrderAndEmptyQueryDoesNotSort()
    {
        var first = Item(8, "Welcome wizard", 7);
        var older = Item(7, "Welcome wizard", 3);
        var dated = Item(9, "Welcome wizard", 7);
        var unknown = Item(10, "Welcome wizard", 8) with { UpdatedAt = null };
        var source = new[] { unknown, older, first, dated };
        var ranked = new PullRequestListQuery(" WELCOME WIZARD ").RankMatches(source, row => row);
        Assert.Equal([8, 9, 7, 10], ranked.Select(row => row.Number));
        Assert.Equal(source, new PullRequestListQuery("  ").RankMatches(source, row => row));
    }

    [Fact]
    public void ExactNumberThenTitleBranchLoginRepositoryAndUnmatchedRows()
    {
        var source = new[]
        {
            Item(3, "No match", 7),
            Item(4, "Other", 7) with { Repository = "owner/24" },
            Item(5, "Other", 7) with { Author = "dev24" },
            Item(6, "Other", 7) with { HeadRefName = "branch-24" },
            Item(7, "change 24", 7), Item(8, "24", 7), Item(24, "Other", 7)
        };
        var ranked = new PullRequestListQuery("24").RankMatches(source, row => row);
        Assert.Equal([24, 8, 7, 6, 5, 4, 3], ranked.Select(row => row.Number));
        Assert.Equal(24, new PullRequestListQuery("#24").RankMatches(source, row => row)[0].Number);
    }
}
