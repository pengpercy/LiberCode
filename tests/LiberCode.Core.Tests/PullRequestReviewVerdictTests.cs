using System.Collections;
using LiberCode.Core.Integrations;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class PullRequestReviewVerdictTests
{
    [Fact]
    public void LatestDecisiveReviewUsesActualTimestampKeepsHostOrderAndAppliesDismissal()
    {
        var json = """
            [{"number":7,"reviewRequests":[{"login":"invited-only"}],"reviews":[
              {"author":{"login":"bilal"},"state":"APPROVED","submittedAt":"2026-07-03T18:00:00+08:00"},
              {"author":{"login":"bilal"},"state":"CHANGES_REQUESTED","submittedAt":"2026-07-03T13:00:00+04:00"},
              {"author":{"login":"octocat"},"state":"CHANGES_REQUESTED","submittedAt":"2026-07-02T08:00:00Z"},
              {"author":{"login":"octocat"},"state":"COMMENTED","submittedAt":"2026-07-04T08:00:00Z"},
              {"author":{"login":"user-x"},"state":"APPROVED","submittedAt":"2026-07-02T08:00:00Z"},
              {"author":{"login":"user-x"},"state":"DISMISSED","submittedAt":"2026-07-02T08:00:00Z"},
              {"author":{"login":"unsubmitted"},"state":"APPROVED","submittedAt":"invalid"},
              {"author":{"login":"bad\nname"},"state":"APPROVED","submittedAt":"2026-07-04T08:00:00Z"}
            ]},{"number":8,"reviewRequests":[{"login":"other"}]}]
            """;
        var parsed = GitHubSourceControlService.ParsePullRequestDetailsJson(json, "owner/repo");
        Assert.Equal(2, parsed.Count);
        Assert.Equal("invited-only", Assert.Single(parsed[0].Reviewers!));
        var verdictProperty = typeof(PullRequestDetail).GetProperty("ReviewVerdicts");
        Assert.NotNull(verdictProperty);
        var verdicts = Assert.IsAssignableFrom<IEnumerable>(verdictProperty.GetValue(parsed[0])).Cast<object>().ToArray();
        Assert.Equal(("bilal", true), Verdict(verdicts[0]));
        Assert.Equal(("octocat", false), Verdict(verdicts[1]));
        Assert.Equal(2, verdicts.Length);
        Assert.Null(verdictProperty.GetValue(parsed[1]));

        static (string, bool) Verdict(object row) =>
            (Assert.IsType<string>(row.GetType().GetProperty("Reviewer")?.GetValue(row)),
                Assert.IsType<bool>(row.GetType().GetProperty("Approved")?.GetValue(row)));
    }
}
