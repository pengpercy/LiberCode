using LiberCode.Core.Integrations;
using LiberCode.Core.Orchestration;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class LinearIssueLinkTests
{
    // Frozen packages/issue-tracker-linear/src/server/LinearIssueTracker.test.ts:142–174.
    [Theory]
    [InlineData("acme", "")]
    [InlineData("acme", "/issue-title")]
    [InlineData("acme", "/old-title?view=all#comment")]
    [InlineData("other-workspace", "")]
    public void KeepsHostWorkspaceScopeAndKeyWithoutStoringTheTitleOrQuery(string workspace, string suffix)
    {
        Assert.True(ChatWebUrls.TryCreate($"https://linear.app/{workspace}/issue/ENG-1{suffix}", out var url));
        Assert.Equal(new LinearIssueLink("linear.app", workspace, "ENG", "ENG-1"), LinearIssueLink.Parse(url));
    }

    [Theory]
    [InlineData("http://linear.app/acme/issue/ENG-1")]
    [InlineData("https://example.com/acme/issue/ENG-1")]
    [InlineData("https://linear.app.example.com/acme/issue/ENG-1")]
    [InlineData("https://linear.app:444/acme/issue/ENG-1")]
    [InlineData("https://linear.app/acme/team/ENG-1")]
    [InlineData("https://linear.app//issue/ENG-1")]
    [InlineData("https://linear.app/acme/issue/")]
    [InlineData("https://linear.app/acme/issue/ENG-0")]
    [InlineData("https://linear.app/acme/issue/eng-1")]
    [InlineData("https://linear.app/acme/issue/ENG-1extra")]
    public void OrdinaryWebDestinationsAreNotIssues(string text)
    {
        Assert.True(ChatWebUrls.TryCreate(text, out var url));
        Assert.Null(LinearIssueLink.Parse(url));
    }

    [Fact]
    public void ScopeCanIncludeDigitsAndUnderscoresAndIssueKeysAreNotMachineIntegers()
    {
        const string key = "A_2-987654321098765432109876543210";
        Assert.Equal(new LinearIssueLink("linear.app", "Acme", "A_2", key),
            LinearIssueLink.Parse(new Uri($"https://LINEAR.APP:443/Acme/issue/{key}?view=team")));
    }

    [Theory]
    [InlineData("https://person@linear.app/acme/issue/ENG-1")]
    [InlineData("https://linear.app/acme/issue/ENG-01")]
    [InlineData("https://linear.app/acme/issue/1ENG-1")]
    [InlineData("https://linear.app/acme/issue/%45NG-1")]
    [InlineData("https://linear.app/acme%2Fother/issue/ENG-1")]
    [InlineData("https://linear.app/acme/issue/ENG-1/../ENG-2")]
    public void AmbiguousOrNoncanonicalIdentityStaysGeneric(string text) =>
        Assert.Null(LinearIssueLink.Parse(new Uri(text)));
}
