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

    private static PullRequestDetail Item(int number, string title, IReadOnlyList<string>? labels) =>
        new(number, title, "OPEN", "", "fixture/repository", "feature", "main", "", 1, 0, 1, "", null, Labels: labels);
}
