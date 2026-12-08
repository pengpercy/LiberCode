using LiberCode.Core.Integrations;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3PullRequestDetailProjectionTests
{
    [Fact]
    public void KeepsTheFirstReadOfAnExactCommentIdAndPreservesLaterUniqueComments()
    {
        const string payload = """
            [{
              "number":7,"title":"Fixture",
              "comments":[
                {"id":"c1","body":"refreshed","author":{"login":"reviewer"}},
                {"id":"c2","body":"already in base"},
                {"id":"c2","body":"stale page copy"},
                {"id":"c3","body":"next page","createdAt":"2026-07-01T00:00:00Z"}
              ]
            }]
            """;

        var pull = Assert.Single(GitHubSourceControlService.ParsePullRequestDetailsJson(payload, "fixture/repo"));

        Assert.Equal(["refreshed", "already in base", "next page"], pull.Comments!.Select(comment => comment.Body));
        Assert.Equal("reviewer", pull.Comments![0].Author);
        Assert.Equal(DateTimeOffset.Parse("2026-07-01T00:00:00Z"), pull.Comments![2].CreatedAt);
    }

    [Fact]
    public void DuplicateDetectionNeverCrossesPullRequestsOrMergesUnidentifiedReplies()
    {
        const string payload = """
            [
              {"number":7,"comments":[
                {"id":"fixture-id","body":"same reply"},
                {"id":"fixture-ID","body":"same reply"},
                {"id":"","body":"same reply"},
                {"body":"same reply"},
                null,"noise"
              ]},
              {"number":8,"comments":[{"id":"fixture-id","body":"another pull request"}]}
            ]
            """;

        var pulls = GitHubSourceControlService.ParsePullRequestDetailsJson(payload, "fixture/repo");

        Assert.Equal([7, 8], pulls.Select(pull => pull.Number));
        Assert.Equal(4, pulls[0].Comments!.Count);
        Assert.All(pulls[0].Comments!, comment => Assert.Equal("same reply", comment.Body));
        Assert.Equal("another pull request", Assert.Single(pulls[1].Comments!).Body);
    }

    [Fact]
    public void NativeDetailDisplaysTheReadUrlWithoutSubstitutingTheRepositoryHost()
    {
        const string payload = """
            [{"number":7,"title":"Fixture","url":"https://review.example.invalid/fixture/repo/pull/7"}]
            """;

        var pull = Assert.Single(GitHubSourceControlService.ParsePullRequestDetailsJson(payload, "fixture/repo"));

        // This is the read model only. It never passes the URL to an opener.
        Assert.Equal("https://review.example.invalid/fixture/repo/pull/7", pull.Url);
        Assert.Equal("fixture/repo", pull.Repository);
    }
}
