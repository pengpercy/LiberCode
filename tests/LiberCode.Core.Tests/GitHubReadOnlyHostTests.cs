using LiberCode.Core.Integrations;
using LiberCode.Core.Projects;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class GitHubReadOnlyHostTests
{
    [Fact]
    public async Task KnownUnsupportedFetchHostsDoNotCallGhEvenWithAGitHubPushUrl()
    {
        var calls = new List<string>();
        var service = new GitHubSourceControlService(new ProjectMachine("fixture", (_, executable, args, _, _, _) =>
        {
            calls.Add(executable);
            Assert.Equal("git", executable);
            Assert.Equal(new[] { "remote", "-v" }, args);
            return Task.FromResult((0, """
                origin  git@altssh.gitlab.com:team/group/repo.git (fetch) [blob:none]
                origin  git@github.com:team/repo.git (push)
                archive https://user:fixture-secret@bitbucket.org/team/repo (fetch)
                sync    ssh://git@ssh.dev.azure.com/v3/org/team/repo (fetch)
                """.ReplaceLineEndings("\r\n"), ""));
        }));

        var (pullRequests, pullRequestError) = await service.GetOpenPullRequestsAsync("fixture");
        var (issues, issueError) = await service.GetOpenIssuesAsync("fixture");
        Assert.Empty(pullRequests);
        Assert.Empty(issues);
        var error = Assert.IsType<string>(pullRequestError);
        Assert.Equal(error, issueError);
        Assert.Contains("暂不支持", error);
        Assert.Contains("GitLab", error);
        Assert.Contains("Bitbucket", error);
        Assert.Contains("Azure DevOps", error);
        Assert.DoesNotContain("fixture-secret", error);
        Assert.Equal(new[] { "git", "git" }, calls);
    }

    [Theory]
    [InlineData("upstream ssh://git@ssh.github.com:443/team/repo.git (fetch)")]
    [InlineData("upstream git@enterprise.example:team/repo.git (fetch)")]
    [InlineData("upstream https://gitlab.com.example/team/repo.git (fetch)")]
    [InlineData("upstream /home/example/repository with space (fetch)")]
    public async Task MixedOrUnverifiedHostsKeepGhResolutionAndLegitimateEmptyLists(string fetch)
    {
        var calls = new List<string>();
        var service = new GitHubSourceControlService(new ProjectMachine("fixture", (_, executable, args, _, environment, _) =>
        {
            calls.Add(executable);
            if (executable == "git")
                return Task.FromResult((0, "origin git@gitlab.com:team/repo.git (fetch)\n" + fetch, ""));
            Assert.Equal("gh", executable);
            Assert.Equal(new[] { "pr", "list" }, args.Take(2));
            Assert.Equal("1", environment!["GH_PROMPT_DISABLED"]);
            return Task.FromResult((0, "[]", ""));
        }));

        var (pullRequests, error) = await service.GetOpenPullRequestsAsync("fixture");
        Assert.Empty(pullRequests);
        Assert.Null(error);
        Assert.Equal(new[] { "git", "gh" }, calls);
    }
}
