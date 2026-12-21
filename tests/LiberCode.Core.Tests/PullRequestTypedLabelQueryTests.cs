using LiberCode.Core.Integrations;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class PullRequestTypedLabelQueryTests
{
    [Fact]
    public void FrozenQuotedLabelNegationAndResidualTextMatchOnlyOneOriginalRow()
    {
        var source = new[]
        {
            Item(1, "Fix the parser", ["needs design"]),
            Item(2, "Fix the parser", ["needs design", "wip"]),
            Item(3, "Fix the parser", ["needs", "design"]),
            Item(4, "Rewrite the renderer", ["needs design"]),
            Item(5, "Fix the parser", null),
            Item(6, "Fix the parser", ["needs design review"]),
        };
        var query = new PullRequestListQuery("label:\"needs design\" -label:wip Fix the parser");
        var result = query.RankMatches(source.Where(query.Matches), row => row);
        Assert.Same(source[0], Assert.Single(result));
    }

    [Fact]
    public void ExclusionRequiresKnownLabelsAndDoesNotTreatUnknownOrMalformedQualifiersAsFilters()
    {
        var empty = Item(1, "Fix the parser", []);
        var unavailable = Item(2, "Fix the parser", null);
        var exactExclusion = Item(3, "Fix the parser", ["WIP"]);
        var longerLabel = Item(4, "Fix the parser", ["wip followup"]);
        var query = new PullRequestListQuery("-label:wip Fix the parser");
        Assert.True(query.Matches(empty));
        Assert.False(query.Matches(unavailable));
        Assert.False(query.Matches(exactExclusion));
        Assert.True(query.Matches(longerLabel));
        Assert.False(new PullRequestListQuery("filter:open Fix the parser").Matches(empty));
        Assert.False(new PullRequestListQuery("label:\"unfinished Fix the parser").Matches(empty));
    }

    [Fact]
    public void WireLabelObservationDistinguishesUnknownMetadataFromConfirmedEmpty()
    {
        var rows = GitHubSourceControlService.ParsePullRequestDetailsJson("""
            [
              {"number":1},
              {"number":2,"labels":null},
              {"number":3,"labels":{"name":"wip"}},
              {"number":4,"labels":[{}]},
              {"number":5,"labels":[{"name":"needs design"},{"name":7}]},
              {"number":6,"labels":[{"name":"  "}]},
              {"number":7,"labels":[]},
              {"number":8,"labels":[{"name":"Needs Design"}]},
              {"number":9,"labels":[{"name":"wip"}]}
            ]
            """, "fixture/repo");

        Assert.Equal(Enumerable.Range(1, 9), rows.Select(row => row.Number));
        Assert.All(rows.Take(6), row => Assert.Null(row.Labels));
        Assert.Empty(Assert.IsAssignableFrom<IReadOnlyList<string>>(rows[6].Labels));
        Assert.Equal(["Needs Design"], rows[7].Labels);
        Assert.Equal(["wip"], rows[8].Labels);

        var exclude = new PullRequestListQuery("-label:wip");
        Assert.Equal([7, 8], rows.Where(exclude.Matches).Select(row => row.Number));
        var include = new PullRequestListQuery("label:\"needs design\"");
        Assert.Same(rows[7], Assert.Single(rows.Where(include.Matches)));
    }

    [Fact]
    public void FrozenPositiveLabelQualifierGroupsAreAndedWithAlternativesInsideEachGroup()
    {
        var rows = new[]
        {
            Item(1, "First", ["bug", "b"]),
            Item(2, "Second", ["BUG", "A"]),
            Item(3, "Third", ["bug", "a", "b"]),
            Item(4, "No alternatives", ["bug"]),
            Item(5, "No bug", ["a", "b"]),
            Item(6, "A comma is one distinct label", ["bug", "a,b"]),
            Item(7, "Known empty metadata", []),
            Item(8, "Unknown metadata", null),
            Item(9, "label:bug label:a,b shown in the title is not a label", [])
        };
        var query = new PullRequestListQuery("label:bug label:a,b");
        var winners = query.RankMatches(rows.Where(query.Matches), row => row);
        Assert.Collection(winners, row => Assert.Same(rows[0], row), row => Assert.Same(rows[1], row),
            row => Assert.Same(rows[2], row));
    }

    [Fact]
    public void AlternativesCombineWithExistingExactExclusionsAndResidualText()
    {
        var rows = new[]
        {
            Item(1, "Fix the parser", ["bug", "a", "WIP"]),
            Item(2, "Parser rewrite", ["bug", "b"]),
            Item(3, "Fix the parser", ["bug", "b", "wip followup"]),
            Item(4, "Fix the parser", ["a"]),
            Item(5, "Fix the parser", null),
        };
        var query = new PullRequestListQuery("label:bug -label:wip label:a,b Fix the parser");
        Assert.Same(rows[2], Assert.Single(query.RankMatches(rows.Where(query.Matches), row => row)));
    }

    [Fact]
    public void QuotedCommaRemainsAnExactLabelForInclusionAndExclusion()
    {
        var rows = new[]
        {
            Item(1, "Exact", ["bug", "a,b"]),
            Item(2, "Separate", ["bug", "a", "b"]),
            Item(3, "Empty", []),
            Item(4, "Unknown", null),
        };
        var include = new PullRequestListQuery("""label:bug label:"a,b" """);
        Assert.Same(rows[0], Assert.Single(rows.Where(include.Matches)));
        var exclude = new PullRequestListQuery("""label:bug -label:"a,b" """);
        Assert.Same(rows[1], Assert.Single(rows.Where(exclude.Matches)));
    }

    [Theory]
    [InlineData("-label:a,b")]
    [InlineData("label:a,")]
    [InlineData("label:,b")]
    [InlineData("label:a,,b")]
    public void MalformedAndNegativeUnquotedAlternativesStayLiteral(string token)
    {
        var query = new PullRequestListQuery(token);
        Assert.True(query.Matches(Item(1, $"Document the literal {token}", null)));
        Assert.False(query.Matches(Item(2, "No mention in visible text", ["a", "b", "a,b"])));
        Assert.False(query.Matches(Item(3, "Also no literal", [])));
    }

    private static PullRequestDetail Item(int number, string title, IReadOnlyList<string>? labels) =>
        new(number, title, "OPEN", "", "fixture/repository", "feature", "main", "", 1, 0, 1, "", null, Labels: labels);
}
