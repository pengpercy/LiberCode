using System.Text.Json;
using LiberCode.Core.Integrations;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class PullRequestDraftContextTests
{
    [Theory]
    [InlineData("COMPLETED", "FAILURE", true)]
    [InlineData("COMPLETED", "CANCELLED", true)]
    [InlineData("COMPLETED", "ACTION_REQUIRED", false)]
    [InlineData("IN_PROGRESS", "FAILURE", false)]
    [InlineData("ERROR", "", true)]
    [InlineData("PENDING", "", false)]
    [InlineData("COMPLETED", "SUCCESS", false)]
    public void OnlyFailedChecksProduceTheExactPublicRepositoryLink(string status, string conclusion, bool eligible)
    {
        const string url = "https://github.com/fixture/repo/pull/712";
        var json = JsonSerializer.Serialize(new[] { new
        {
            number = 712, title = "untrusted text", state = "OPEN", url,
            statusCheckRollup = string.IsNullOrEmpty(conclusion)
                ? new object[] { new { context = "untrusted metadata", state = status } }
                : new object[] { new { name = "untrusted metadata", status, conclusion } }
        } });
        var pr = Assert.Single(GitHubSourceControlService.ParsePullRequestDetailsJson(json, "fixture/repo"));
        Assert.Equal(eligible ? url : null, PullRequestDraftContext.CanonicalFailedChecksUrl(pr, "github.com/fixture/repo"));
        Assert.Null(PullRequestDraftContext.CanonicalFailedChecksUrl(pr, "github.com/fixture/other"));
        Assert.Null(PullRequestDraftContext.CanonicalFailedChecksUrl(pr with { Url = url + "?untrusted=1" }, "github.com/fixture/repo"));
    }
}
