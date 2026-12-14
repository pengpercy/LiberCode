using LiberCode.Core.Git;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class GitCloneShorthandTests
{
    [Theory]
    [InlineData("imputnet/helium", "https://github.com/imputnet/helium.git")]
    [InlineData("  pingdotgg/t3code  ", "https://github.com/pingdotgg/t3code.git")]
    [InlineData("A-2/Project_v1.0.git", "https://github.com/A-2/Project_v1.0.git")]
    [InlineData("a/.github", "https://github.com/a/.github.git")]
    public void OffersAnExactReviewUrlOnlyOnce(string input, string url)
    {
        Assert.Equal(url, GitProjectClone.ExpandGitHubShorthand(input));
        Assert.Null(GitProjectClone.ExpandGitHubShorthand(url));
    }

    [Fact]
    public void AcceptsAtMostThirtyNineOwnerCharacters()
    {
        var owner = new string('a', 39);
        Assert.Equal($"https://github.com/{owner}/x.git", GitProjectClone.ExpandGitHubShorthand($"{owner}/x"));
        Assert.Null(GitProjectClone.ExpandGitHubShorthand($"{owner}b/x"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("project")]
    [InlineData("owner/")]
    [InlineData("owner//")]
    [InlineData("/repo")]
    [InlineData("-owner/repo")]
    [InlineData("my_team/repo")]
    [InlineData("owner/with space")]
    [InlineData("owner/项目")]
    [InlineData("owner/.")]
    [InlineData("owner/..")]
    [InlineData("owner/.git")]
    [InlineData("owner/repo?x")]
    [InlineData("owner/repo#fragment")]
    [InlineData("owner/repo%2Fsub")]
    [InlineData("group/subgroup/project")]
    [InlineData("https://gitlab.com/group/project.git")]
    [InlineData("git@github.com:owner/repo.git")]
    [InlineData("/srv/git/repo.git")]
    [InlineData(@"C:\git\repo")]
    [InlineData(@"\\server\repo")]
    [InlineData("./repo")]
    public void LeavesOtherInputsForNormalValidation(string? input) =>
        Assert.Null(GitProjectClone.ExpandGitHubShorthand(input));
}
