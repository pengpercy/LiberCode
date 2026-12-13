using System.Text.Json;
using LiberCode.Core.Integrations;
using LiberCode.Core.Orchestration;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3PullRequestAnchorBoundaryTests
{
    private const string GitHub = "https://github.com/owner/repo/pull/7";
    private const string GitLab = "https://gitlab.com/group/repo/-/merge_requests/7";
    private const string Forgejo = "https://codeberg.org/owner/repo/pulls/7";

    [Theory]
    [InlineData(GitHub + "#issuecomment-123", true)]
    [InlineData(GitHub + "#issuecomment-0", false)]
    [InlineData(GitHub + "#issuecomment-01", false)]
    [InlineData(GitHub + "#issuecomment-%31", false)]
    [InlineData(GitHub + "#issuecomment-1z", false)]
    [InlineData(GitHub + "?x=y#issuecomment-123", false)]
    [InlineData(GitHub + "#discussion_r123", false)]
    [InlineData(GitHub + "#pullrequestreview-123", false)]
    [InlineData("https://github.com/owner/repo/pull/8#issuecomment-123", false)]
    [InlineData("https://github.com/other/repo/pull/7#issuecomment-123", false)]
    [InlineData("https://github.com/owner/repo/sub/../pull/7#issuecomment-123", false)]
    [InlineData("https://user@github.com/owner/repo/pull/7#issuecomment-123", false)]
    [InlineData("https://github.com:8443/owner/repo/pull/7#issuecomment-123", false)]
    [InlineData("https://github.com.example/owner/repo/pull/7#issuecomment-123", false)]
    public void OnlyLiteralSamePullIssueAnchorsSurviveInMemory(string url, bool valid)
    {
        var payload = JsonSerializer.Serialize(new[]
        {
            new { number = 7, url = GitHub, comments = new[] { new { body = "Unchanged", url } } }
        });
        var row = Assert.Single(GitHubSourceControlService.ParsePullRequestDetailsJson(payload, "owner/repo"));
        var comment = Assert.Single(row.Comments!);
        Assert.Equal("Unchanged", comment.Body);
        Assert.Equal(valid ? url : null, comment.IssueCommentUrl);
        Assert.DoesNotContain("issuecomment-", JsonSerializer.Serialize(comment), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(GitHub, true)]
    [InlineData("https://GITHUB.COM/Owner/Repo/pull/7/", true)]
    [InlineData(GitHub + "#discussion_r123", false)]
    [InlineData(GitHub + "#r123", false)]
    [InlineData(GitHub + "#issuecomment-123", false)]
    [InlineData(GitHub + "#pullrequestreview-123", false)]
    [InlineData(GitHub + "/checks?check_run_id=1", false)]
    [InlineData(GitHub + "/commits", false)]
    [InlineData(GitHub + "/files", false)]
    [InlineData(Forgejo, false)]
    [InlineData(GitLab, false)]
    [InlineData("https://github.com/owner/repo-b/pull/7", false)]
    [InlineData("https://github.com/owner/repo/pull/8", false)]
    [InlineData("https://github.com/owner/repo/PULL/7", false)]
    [InlineData("https://github.com/owner/repo/section/../pull/7", false)]
    [InlineData("https://github.com/owner/repo/pull/7//", false)]
    public void DraftSuggestionRequiresTheExactAlreadyAdmittedRoot(string url, bool admitted)
    {
        var scope = Assert.IsType<ComposerPullRequestMatches.Repository>(
            ComposerPullRequestMatches.Repository.FromVerifiedRoute("github.com/owner/repo"));
        var row = new PullRequestDetail(7, "Fixture", "OPEN", url, "owner/repo", "feature", "main", "fixture", 0, 0, 0, "", UpdatedAt: null);
        var result = ComposerPullRequestMatches.FromRepositorySnapshot(scope, row);
        Assert.Equal(admitted, result is not null);
        if (result is not null)
        {
            Assert.Equal(new ComposerPullRequestMatches.Identity(scope, 7), result.Key);
            Assert.EndsWith("/pull/7" + (url.EndsWith('/') ? "/" : "") + ")", result.Markdown, StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData(GitLab, true)]
    [InlineData(GitLab + "#NOTE_5", false)]
    [InlineData(GitLab + "/diffs", false)]
    [InlineData(GitLab + "?file=bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb", false)]
    [InlineData("https://gitlab.com/group/other/-/merge_requests/7", false)]
    public void GitLabListProjectsOnlyItsConfirmedRootAndNotAnchoredReviewRoutes(string url, bool admitted)
    {
        // Exercise the existing JSON projection after admission. No repository
        // inspection, transport, tokens or UI handoff are involved.
        using var response = JsonDocument.Parse(JsonSerializer.Serialize(new[]
        {
            new
            {
                iid = 7, project_id = 101, target_project_id = 101, title = "Fixture", state = "opened", web_url = url,
                labels = Array.Empty<string>(), assignees = Array.Empty<object>(), reviewers = Array.Empty<object>()
            }
        }));
        var checkout = new GitLabCheckout("/fixture", "synthetic origin", "group/repo");
        if (!admitted)
        {
            Assert.Equal(GitLabReadFailure.UnexpectedResponse, Assert.Throws<GitLabReadException>(() =>
                GitLabReviewService.Decode(checkout, 101, response.RootElement, GitLabReviewKind.MergeRequest)).Failure);
            return;
        }

        var row = Assert.Single(GitLabReviewService.Decode(checkout, 101, response.RootElement, GitLabReviewKind.MergeRequest));
        Assert.Equal(7, row.Number);
        Assert.Equal(GitLab, row.Url);
        Assert.Equal(GitLabReviewKind.MergeRequest, row.Kind);
    }

    [Fact]
    public void ExistingGenericWebClassifierPreservesOpaqueReviewDiffAndCommitTextWithoutClaimingNativeAdmission()
    {
        var hash = new string('a', 40);
        var digest = new string('b', 40);
        foreach (var address in new[]
        {
            GitHub + "#discussion_r123", GitHub + "#r123", GitHub + "#pullrequestreview-123",
            GitHub + "/changes#diff-" + new string('b', 64) + "L12-R15",
            GitHub + "/commits/" + hash + "#diff-abcR5",
            Forgejo + "/commits/" + hash + "#diff-abcR5",
            GitLab + "/diffs?commit_id=" + hash + "#" + digest,
            GitLab + "/diffs?file=" + digest + "#NOTE_5",
            "https://bitbucket.org/workspace/repo/pull-requests/7/diff#unknown",
            "https://dev.azure.com/org/project/_git/repo/pullrequest/7?_a=files#unknown"
        })
        {
            Assert.True(ChatWebUrls.TryCreate(address, out var uri));
            Assert.Equal(address, uri.AbsoluteUri);
        }
    }
}
