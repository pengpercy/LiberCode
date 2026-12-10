using System.Text.Json;
using LiberCode.Core.Integrations;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class GitHubMergedWorktreeEvidenceTests
{
    private static readonly string Tip = new('a', 40);

    [Fact]
    public void SquashedWorktreeAcceptsOnlyTheExactMergedHead()
    {
        Assert.True(Matches(PullRequest("MERGED", "main", "feature", Tip)));
    }

    [Theory]
    [InlineData("MERGED", "main", "feature", 'c')]
    [InlineData("MERGED", "release", "feature", 'a')]
    [InlineData("MERGED", "main", "other", 'a')]
    [InlineData("OPEN", "main", "feature", 'a')]
    public void SquashedWorktreeRejectsNonmatchingPullRequests(string state, string target, string branch, char head)
    {
        Assert.False(Matches(PullRequest(state, target, branch, new string(head, 40))));
    }

    [Fact]
    public void MissingOrOpenPullRequestDoesNotProveMerge()
    {
        Assert.False(Matches("[]"));
        Assert.False(Matches(PullRequest("OPEN", "main", "feature", Tip)));
    }

    private static bool Matches(string value) =>
        GitHubSourceControlService.MatchMergedHead(value, "team/project", "main", "feature", Tip);

    private static string PullRequest(string state, string target, string branch, string head) =>
        JsonSerializer.Serialize(new[]
        {
            new
            {
                state, baseRefName = target, headRefName = branch, headRefOid = head,
                headRepository = new { nameWithOwner = "team/project" }
            }
        });
}
