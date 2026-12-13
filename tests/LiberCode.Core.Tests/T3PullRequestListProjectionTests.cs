using LiberCode.Core.Integrations;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3PullRequestListProjectionTests
{
    [Fact]
    public void PassingFilterKeepsUnknownButExcludesFailedAndIncompleteRollups()
    {
        var rows = GitHubSourceControlService.ParsePullRequestDetailsJson("""
            [
              {"number":1,"statusCheckRollup":[{"status":"COMPLETED","conclusion":"SUCCESS"}]},
              {"number":2,"statusCheckRollup":[{"state":"SUCCESS"},{"status":"COMPLETED","conclusion":"FAILURE"}]},
              {"number":3,"statusCheckRollup":[{"status":"IN_PROGRESS"}]},
              {"number":4},
              {"number":5,"statusCheckRollup":[{"state":"SUCCESS"},{"status":"COMPLETED","conclusion":"SKIPPED"}]},
              {"number":6,"statusCheckRollup":[{"state":"PENDING"}]},
              {"number":7,"statusCheckRollup":[{"status":"QUEUED","conclusion":"SUCCESS"}]},
              {"number":8,"statusCheckRollup":[{"status":"COMPLETED","conclusion":"ACTION_REQUIRED"}]},
              {"number":9,"statusCheckRollup":[{"status":"COMPLETED","conclusion":"CANCELLED"}]},
              {"number":10,"statusCheckRollup":[{"status":"COMPLETED","conclusion":"NEUTRAL"}]}
            ]
            """, "fixture/repo");

        Assert.Equal([1, 4, 5, 10], rows.Where(PullRequestListProjection.MatchesPassingOrUnknownChecks).Select(item => item.Number));
    }

    [Fact]
    public void PassingOpenRowsComeBeforeOtherOpenRowsAndFinishedRows()
    {
        var rows = GitHubSourceControlService.ParsePullRequestDetailsJson("""
            [
              {"number":1,"state":"MERGED","updatedAt":"2026-09-01T00:00:00Z"},
              {"number":2,"state":"OPEN","additions":2,"statusCheckRollup":[{"status":"IN_PROGRESS","conclusion":""}]},
              {"number":3,"state":"OPEN","additions":10,"statusCheckRollup":[{"status":"COMPLETED","conclusion":"SUCCESS"}]},
              {"number":4,"state":"OPEN","additions":1,"statusCheckRollup":[{"state":"SUCCESS"}]},
              {"number":5,"state":"OPEN","updatedAt":"2026-08-01T00:00:00Z"},
              {"number":6,"state":"OPEN","additions":3,"statusCheckRollup":[{"status":"COMPLETED","conclusion":"FAILURE"}]},
              {"number":7,"state":"OPEN","statusCheckRollup":[{"status":"QUEUED","conclusion":"SUCCESS"}]}
            ]
            """, "fixture/repo");

        var ranked = PullRequestListProjection.Rank(rows);

        Assert.Equal([4, 3, 2, 6, 5, 7, 1], ranked.Select(row => row.Number));
        Assert.Equal([1, 2, 3, 4, 5, 6, 7], rows.Select(row => row.Number));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ExactDuplicatesKeepNewestKnownReadWithoutCombiningDifferentHosts(bool reverse)
    {
        var rows = GitHubSourceControlService.ParsePullRequestDetailsJson("""
            [
              {"number":4,"url":"https://foo.example.invalid/fixture/repo/pull/4","title":"Older","updatedAt":"2026-07-01T00:00:00Z"},
              {"number":4,"url":"https://foo.example.invalid/fixture/repo/pull/4","title":"Updated","updatedAt":"2026-07-02T00:00:00Z"},
              {"number":4,"url":"https://bar.example.invalid/fixture/repo/pull/4","title":"Different host","updatedAt":"2026-07-03T00:00:00Z"},
              {"number":4,"title":"Unknown identity"}
            ]
            """, "fixture/repo");

        var ranked = PullRequestListProjection.Rank(reverse ? rows.Reverse().ToArray() : rows);

        Assert.Equal(["Different host", "Updated", "Unknown identity"], ranked.Select(row => row.Title));
        Assert.StartsWith("https://bar.example.invalid/", ranked[0].Url, StringComparison.Ordinal);
    }
}
