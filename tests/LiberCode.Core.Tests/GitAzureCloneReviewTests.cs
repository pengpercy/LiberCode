using LiberCode.Core.Git;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class GitAzureCloneReviewTests
{
    [Theory]
    [InlineData("git@ssh.dev.azure.com:v3/Fabrikam/Project1/fab_repo",
        "https://dev.azure.com/Fabrikam/Project1/_git/fab_repo")]
    [InlineData("git@ssh.dev.azure.com:v3/Org-2/Project_v1.0/Sample.git",
        "https://dev.azure.com/Org-2/Project_v1.0/_git/Sample.git")]
    public void ExactLiteralAzureSuggestionIsOneWayAndPreservesSegmentCase(string input, string expected)
    {
        Assert.Equal(expected, GitProjectClone.SuggestHttpsFromAzureScp(input));
        Assert.Null(GitProjectClone.SuggestHttpsFromAzureScp(expected));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("git@ssh.dev.azure.com.evil.invalid:v3/Fabrikam/Project1/fab_repo")]
    [InlineData("git@SSH.dev.azure.com:v3/Fabrikam/Project1/fab_repo")]
    [InlineData("git@ssh.dev.azure.com.:v3/Fabrikam/Project1/fab_repo")]
    [InlineData("alice@ssh.dev.azure.com:v3/Fabrikam/Project1/fab_repo")]
    [InlineData("git:secret@ssh.dev.azure.com:v3/Fabrikam/Project1/fab_repo")]
    [InlineData("ssh://git@ssh.dev.azure.com/v3/Fabrikam/Project1/fab_repo")]
    [InlineData("ssh://git@ssh.dev.azure.com:2222/v3/Fabrikam/Project1/fab_repo")]
    [InlineData("git@ssh.dev.azure.com:2222/v3/Fabrikam/Project1/fab_repo")]
    [InlineData("git@ssh.dev.azure.com:v2/Fabrikam/Project1/fab_repo")]
    [InlineData("git@ssh.dev.azure.com:v3/Fabrikam/Project1/%66ab_repo")]
    [InlineData("git@ssh.dev.azure.com:v3/Fabrikam/Project1/fab%2Frepo")]
    [InlineData("git@ssh.dev.azure.com:v3/Fabrikam/../fab_repo")]
    [InlineData("git@ssh.dev.azure.com:v3/Fabrikam/./fab_repo")]
    [InlineData("git@ssh.dev.azure.com:v3/Fabrikam/Project1/fab_repo.")]
    [InlineData("git@ssh.dev.azure.com:v3/Fabrikam/Project1/.git")]
    [InlineData("git@ssh.dev.azure.com:v3/Fabrikam/Project1/fab_repo?x=1")]
    [InlineData("git@ssh.dev.azure.com:v3/Fabrikam/Project1/fab_repo#x")]
    [InlineData("git@ssh.dev.azure.com:v3/Fabrikam//fab_repo")]
    [InlineData("git@ssh.dev.azure.com:v3/Fabrikam/Project1/fab_repo/")]
    [InlineData("git@ssh.dev.azure.com:v3/Fabrikam/Project1/extra/fab_repo")]
    [InlineData("git@ssh.dev.azure.com:v3/Fabrikam/Project1/fab repo")]
    [InlineData("git@ssh.dev.azure.com:v3/Fabrikam/Project1/fab\\repo")]
    [InlineData("git@ssh.dev.azure.com:v3/Fabrikam/Project1/项目")]
    [InlineData("git@ssh.dev.azure.com:v3/Fabrikam/Project1/fab_repo\n")]
    [InlineData(" git@ssh.dev.azure.com:v3/Fabrikam/Project1/fab_repo")]
    [InlineData("git@ssh.dev.azure.com:v3/Fabrikam/Project1/fab_repo ")]
    [InlineData("git@github.com:Fabrikam/Project1/fab_repo")]
    [InlineData("https://dev.azure.com/Fabrikam/Project1/_git/fab_repo")]
    public void RefusesAnyInputOutsideTheLiteralSupportedSubset(string? input) =>
        Assert.Null(GitProjectClone.SuggestHttpsFromAzureScp(input));

    [Fact]
    public void BoundsEverySegmentIndividuallyWithoutNormalizing()
    {
        var max = new string('x', 128);
        var tooLong = max + "x";
        const string prefix = "git@ssh.dev.azure.com:v3/";
        Assert.Equal($"https://dev.azure.com/{max}/{max}/_git/{max}",
            GitProjectClone.SuggestHttpsFromAzureScp($"{prefix}{max}/{max}/{max}"));
        Assert.Null(GitProjectClone.SuggestHttpsFromAzureScp($"{prefix}{tooLong}/p/r"));
        Assert.Null(GitProjectClone.SuggestHttpsFromAzureScp($"{prefix}o/{tooLong}/r"));
        Assert.Null(GitProjectClone.SuggestHttpsFromAzureScp($"{prefix}o/p/{tooLong}"));
    }
}
