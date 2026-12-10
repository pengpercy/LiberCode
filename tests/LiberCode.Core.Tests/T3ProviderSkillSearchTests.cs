using LiberCode.Core.Orchestration;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3ProviderSkillSearchTests
{
    [Theory]
    [InlineData("$review")] // Frozen apps/web/src/providerSkillSearch.test.ts:17.
    [InlineData("€$review")]
    public void FindsExistingNamesBehindCurrencyAliases(string input)
    {
        ProviderSkillSearchFields[] candidates = [new("review", "Review"), new("browser", "Agent Browser")];
        Assert.Equal("review", Assert.Single(Rank(candidates, input)).Name);
    }

    [Fact] // Frozen apps/web/src/providerSkillSearch.test.ts:22.
    public void FindsAbbreviationsInOrderedNameCharacters()
    {
        ProviderSkillSearchFields[] candidates =
            [new("github", "Github"), new("agent-browser", "Agent Browser"), new("gh-fix-ci", "Gh Fix Ci")];
        Assert.Equal("gh-fix-ci", Assert.Single(Rank(candidates, "gfc")).Name);
    }

    [Fact]
    public void ExactNamePrecedesFuzzyAndLimitsPreserveOrder()
    {
        ProviderSkillSearchFields[] candidates =
            [new("gh-fix-ci", "Gh Fix Ci"), new("gfc", "Exact"), new("gfc", "Duplicate")];
        Assert.Equal(["gfc", "gh-fix-ci"], Rank(candidates, "gfc").Select(entry => entry.Name).ToArray());
        Assert.Equal("Exact", Assert.Single(ProviderSkillSearch.Rank(candidates, item => item, "gfc", 1)).Label);
    }

    private static IReadOnlyList<ProviderSkillSearchFields> Rank(ProviderSkillSearchFields[] items, string query) =>
        ProviderSkillSearch.Rank(items, item => item, query);
}
