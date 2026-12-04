using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using LiberCode.Providers;
using Xunit;
using Item = LiberCode.Core.Orchestration.ModelPickerSearch.Fields;

namespace LiberCode.Core.Tests;

public sealed class ModelPickerSearchTests
{
    [Theory]
    [InlineData(null, "")]
    [InlineData("priority", ",\"serviceTier\":\"priority\"")]
    [InlineData("ultrafast", ",\"serviceTier\":\"ultrafast\"")]
    [InlineData("unrecognized", "")]
    public void CodexOnlySendsSupportedServiceTierValues(string? id, string expected) =>
        Assert.Equal(expected, LiberCode.Providers.CodexCliDriver.ServiceTierField(id));

    [Fact]
    public void InconclusiveProbeCanRetainLabelsButNeverRestoresAuthentication()
    {
        var model = new ModelDescriptor("sonnet", "Claude Sonnet", ProviderDriverKind.Claude, ["high"], "high");
        var provider = new ProviderInstanceInfo("claude", ProviderDriverKind.Claude, "Claude", "", true, true, [model],
            new ProviderConfiguration(BinaryPath: "/fixture/claude"));
        var inconclusive = new ProviderDetection(provider with { IsAuthenticated = false, Models = [] }, ProviderHealth.Unverified);
        var result = ProviderCatalogAvailability.RetainModelMetadata(provider, inconclusive);
        Assert.Equal(ProviderHealth.Unverified, result.Health);
        Assert.False(result.Instance.IsAuthenticated);
        Assert.Same(model, Assert.Single(result.Instance.Models));
        Assert.Empty(ProviderCatalogAvailability.RetainModelMetadata(provider,
            inconclusive with { Health = ProviderHealth.SignedOut }).Instance.Models);
        Assert.Empty(ProviderCatalogAvailability.RetainModelMetadata(provider,
            inconclusive with { Instance = inconclusive.Instance with { IsAvailable = false } }).Instance.Models);
        Assert.Empty(ProviderCatalogAvailability.RetainModelMetadata(provider,
            inconclusive with { Instance = inconclusive.Instance with { Configuration = new(BinaryPath: "/other/claude") } }).Instance.Models);
    }

    [Fact]
    public void ModelPickerMatchesPinnedT3OrderingForVersionsExactAndFavorites()
    {
        Item[] catalog =
        [
            new("Claude Opus 5.5", "claudeAgent", "Claude"),
            new("Claude Opus 5", "claudeAgent", "Claude"),
            new("Claude Opus 4.8", "claudeAgent", "Claude"),
            new("Claude Opus 4.7", "claudeAgent", "Claude"),
            new("Claude Opus 4.6", "claudeAgent", "Claude"),
            new("Claude Opus 4.5", "claudeAgent", "Claude", Favorite: true),
            new("GPT-6.1 Sol", "codex", "Codex"),
            new("GPT-6 Sol", "codex", "Codex")
        ];
        string[] Search(string query) => ModelPickerSearch.Rank(catalog, query, item => item).Select(item => item.Name).ToArray();
        Assert.Equal(["Claude Opus 4.5", "Claude Opus 4.8", "Claude Opus 4.7", "Claude Opus 4.6"], Search("opus 4"));
        Assert.Equal(["Claude Opus 5", "Claude Opus 4.5", "Claude Opus 5.5"], Search("claude opus 5"));
        Assert.Equal(["GPT-6 Sol", "GPT-6.1 Sol"], Search(" GPT-6    SOL "));
        Assert.Equal("Claude Opus 4.5", Search("opus")[0]);
        Assert.Equal(["Claude Opus 5.5"], Search("opus 5."));
    }

    [Fact]
    public void SearchMatchesTokensAcrossFieldsAndAllowsOnlyLongEnoughFuzzyTokens()
    {
        var opus = new Item("Claude Opus 4.7", "opencode", "Work Provider", "opencode-pro/opus-4.7",
            "Opus", "GitHub Copilot");
        var deepseek = new Item("DeepSeek V4.1 Flash 1017", "opencode", "Other", "opencode-go/deepseek-v4.1-flash",
            SubProvider: "OpenCode Go");
        Item[] models = [deepseek, opus];
        Item[] Search(string input) => ModelPickerSearch.Rank(models, input, item => item).ToArray();
        Assert.Equal([opus], Search("github work opus"));
        Assert.Equal([opus], Search("coplt op"));
        Assert.Equal([deepseek], Search("deepseek-v4.1-flash"));
        Assert.Equal([deepseek], Search("opencode-go/deepseek-v4.1-flash"));
        Assert.Empty(Search("cp"));
        Assert.Empty(Search("opus missingfield"));
        Assert.Equal("claudeAgent", ModelPickerSearch.DriverId(ProviderDriverKind.Claude));
    }

    [Fact]
    public void ExactShortNameAndFavoriteTieBreakBeforeOriginalOrder()
    {
        var first = new Item("Opus Plus", "claudeAgent", "Claude");
        var second = new Item("Long display", "claudeAgent", "Claude", ShortName: "Opus");
        var third = second with { Favorite = true };
        Assert.Equal([third, second, first], ModelPickerSearch.Rank(new[] { first, second, third }, "opus", item => item).ToArray());
    }
}
