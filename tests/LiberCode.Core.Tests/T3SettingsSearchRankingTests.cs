using LiberCode.Core.Orchestration;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3SettingsSearchRankingTests
{
    [Fact] // Frozen settingsSearch.test.ts:47,105.
    public void MatchesAllTokensAcrossTitlesAndDetailsAndPrefersTheStrongestTitle()
    {
        var remotePairing = new SettingsSearchRanking("  remote   pairing ");
        var exact = remotePairing.Rank(["Remote pairing", "配对"], ["network"]);
        var scattered = remotePairing.Rank(["Network access"], ["remote", "connection pairing"]);
        Assert.Equal(5, exact);
        Assert.Equal(0, scattered);
        Assert.True(exact > scattered);
        Assert.Equal(0, new SettingsSearchRanking("pairing remote").Rank(["Network access"], ["remote", "pairing"]));
        Assert.Equal(-1, remotePairing.Rank(["Network"], ["remote"]));
        Assert.Equal(4, new SettingsSearchRanking("AJUSTE DE LINEA").Rank(["Word wrap", "Ajuste de línea avanzada"], []));
    }

    [Theory] // Frozen settingsSearch.test.ts:149, alias/label mechanism only.
    [InlineData("picker.toggle", 1)]
    [InlineData("mod+shift+m", 1)]
    [InlineData("model picker", 3)]
    public void MatchesTheRememberedSettingAliasesWithoutRequiringAChordOrCommandExecution(string query, int score) =>
        Assert.Equal(score, new SettingsSearchRanking(query).Rank(["Open model picker"],
            ["picker.toggle", "mod+shift+m"]));
}
