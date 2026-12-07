using System.Text.Json;
using LiberCode.Contracts;
using LiberCode.Providers;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class CodexCatalogDetectionTests
{
    [Theory]
    [InlineData("""{"result":{"data":[],"nextCursor":null}}""", ProviderHealth.Ready)]
    [InlineData("""{"result":{"data":[{"id":"hidden-fixture","hidden":true}]}}""", ProviderHealth.Ready)]
    [InlineData("""{"error":{"code":-32603}}""", ProviderHealth.ModelCatalogUnavailable)]
    [InlineData("""{"result":{}}""", ProviderHealth.ModelCatalogUnavailable)]
    [InlineData("""{"result":{"data":null}}""", ProviderHealth.ModelCatalogUnavailable)]
    [InlineData("""{"result":{"data":[{}]}}""", ProviderHealth.ModelCatalogUnavailable)]
    [InlineData("""{"result":{"data":[],"nextCursor":7}}""", ProviderHealth.ModelCatalogUnavailable)]
    public async Task ConfirmedAccountDistinguishesExplicitEmptyCatalogFromMissingOrMalformedResults(
        string response, ProviderHealth expected)
    {
        var detection = await ProviderSetup.ReadCodexCatalogAsync(Json("""{"account":{}}"""), (cursor, _) =>
        {
            Assert.Equal("", cursor);
            return Task.FromResult(Json(response));
        }, CancellationToken.None);

        Assert.Equal(expected, detection.Health);
        Assert.Empty(detection.Models);
    }

    [Theory]
    [InlineData("""{"result":{"data":[{"model":"second"}],"nextCursor":null}}""", true)]
    [InlineData("""{"error":{"code":-32603}}""", false)]
    [InlineData("""{"result":{"data":[{"model":"second"}],"nextCursor":"next-page"}}""", false)]
    public async Task CatalogRequiresAllPagesAndRejectsRepeatedCursorWithoutReturningPartialModels(
        string secondPage, bool complete)
    {
        var requests = new List<string>();
        var detection = await ProviderSetup.ReadCodexCatalogAsync(Json("""{"account":{}}"""), (cursor, _) =>
        {
            requests.Add(cursor);
            return Task.FromResult(Json(cursor.Length == 0
                ? """{"result":{"data":[{"model":"first"}],"nextCursor":"next-page"}}"""
                : secondPage));
        }, CancellationToken.None);

        Assert.Equal(["", "next-page"], requests);
        Assert.Equal(complete ? ProviderHealth.Ready : ProviderHealth.ModelCatalogUnavailable, detection.Health);
        if (complete) Assert.Equal(["first", "second"], detection.Models.Select(model => model.Id));
        else Assert.Empty(detection.Models);
    }

    [Theory]
    [InlineData("""{"account":null,"requiresOpenaiAuth":true}""")]
    [InlineData("""{"requiresOpenaiAuth":true}""")]
    public async Task SignedOutResponseIsNotInterpretedAsAnEmptyCatalog(string response)
    {
        var detection = await ProviderSetup.ReadCodexCatalogAsync(
            Json(response),
            (_, _) => throw new InvalidOperationException("Catalog must not be requested."), CancellationToken.None);
        Assert.Equal(ProviderHealth.SignedOut, detection.Health);
        Assert.Empty(detection.Models);
    }

    [Theory]
    [InlineData("""{"account":null,"requiresOpenaiAuth":false}""", """{"result":{"data":[]}}""", 0)]
    [InlineData("""{"account":null,"requiresOpenaiAuth":false}""", """{"result":{"data":[{"model":"custom/model"}]}}""", 1)]
    [InlineData("""{"requiresOpenaiAuth":false}""", """{"result":{"data":[{"model":"custom/model"}]}}""", 1)]
    public async Task CustomRouteMayReturnModelsButNeverEstablishesOpenAiAuthentication(string response, string catalog, int modelCount)
    {
        var detection = await ProviderSetup.ReadCodexCatalogAsync(Json(response),
            (_, _) => Task.FromResult(Json(catalog)), CancellationToken.None);
        Assert.Equal(ProviderHealth.ReadyWithUnknownLogin, detection.Health);
        Assert.Equal(modelCount, detection.Models.Count);
    }

    [Theory]
    [InlineData("""{}""")]
    [InlineData("""{"account":null}""")]
    [InlineData("""{"account":"malformed","requiresOpenaiAuth":false}""")]
    public async Task MalformedAccountDoesNotGainAuthenticationFromAList(string account)
    {
        var detection = await ProviderSetup.ReadCodexCatalogAsync(Json(account),
            (_, _) => throw new InvalidOperationException("Catalog must not be requested."), CancellationToken.None);
        Assert.Equal(ProviderHealth.Unverified, detection.Health);
        Assert.Empty(detection.Models);
    }

    [Fact]
    public void FailedCatalogRetainsOnlySameInstanceMetadataButConfirmedEmptyDoesNot()
    {
        var oldModel = new ModelDescriptor("old", "Previous model", ProviderDriverKind.Codex, [], "");
        var previous = new ProviderInstanceInfo("codex-fixture", ProviderDriverKind.Codex, "Fixture", "", true, true, [oldModel]);
        var failed = new ProviderDetection(previous with { IsAuthenticated = false, Models = [] }, ProviderHealth.ModelCatalogUnavailable);

        var recoveredLabels = ProviderCatalogAvailability.RetainModelMetadata(previous, failed);
        Assert.Equal(ProviderHealth.ModelCatalogUnavailable, recoveredLabels.Health);
        Assert.False(recoveredLabels.Instance.IsAuthenticated);
        Assert.Same(oldModel, Assert.Single(recoveredLabels.Instance.Models));
        Assert.Empty(ProviderCatalogAvailability.RetainModelMetadata(previous,
            failed with { Instance = failed.Instance with { InstanceId = "other-codex" } }).Instance.Models);

        var empty = new ProviderDetection(previous with { Models = [] }, ProviderHealth.Ready);
        Assert.Same(empty, ProviderCatalogAvailability.RetainModelMetadata(previous, empty));
        Assert.Empty(empty.Instance.Models);
    }

    [Theory]
    [InlineData("same-model", "high", "", "priority", null)]
    [InlineData("same-model", "medium", "medium", "fast", "fast")]
    [InlineData("same-model", "MEDIUM", "", "FAST", null)]
    [InlineData("gpt-6-astra", "low", "medium", "fast", "fast")]
    [InlineData("openai.gpt-6-astra", "low", "medium", "priority", null)]
    public async Task CatalogDefaultsOnlySelectOptionsAdvertisedForThisExactModel(
        string id, string advertisedDefaultEffort, string expectedEffort, string advertisedDefaultTier, string? expectedTier)
    {
        // All unknown IDs are advertised as supported by the neighboring model,
        // not this model. Defaults must not borrow another model's inventory.
        var page = Json($$$"""
            {"result":{"data":[
                {"model":"{{{id}}}","supportedReasoningEfforts":[{"reasoningEffort":"low"},{"reasoningEffort":"medium"}],
                 "defaultReasoningEffort":"{{{advertisedDefaultEffort}}}","serviceTiers":[{"id":"fast","name":"Fast"}],
                 "defaultServiceTier":"{{{advertisedDefaultTier}}}"},
                {"model":"neighbor","supportedReasoningEfforts":[{"reasoningEffort":"high"}],"defaultReasoningEffort":"high",
                 "serviceTiers":[{"id":"priority","name":"Priority"}],"defaultServiceTier":"priority"}
            ]}}
            """);
        var result = await ProviderSetup.ReadCodexCatalogAsync(Json("""{"account":{}}"""),
            (_, _) => Task.FromResult(page), CancellationToken.None);

        Assert.Equal(ProviderHealth.Ready, result.Health);
        var selected = Assert.Single(result.Models, item => item.Id == id);
        Assert.Equal(["low", "medium"], selected.EffortLevels);
        Assert.Equal("fast", Assert.Single(selected.ServiceTiers!).Id);
        Assert.Equal(expectedEffort, selected.DefaultEffort);
        Assert.Equal(expectedTier, selected.DefaultServiceTier);
        var neighbor = Assert.Single(result.Models, item => item.Id == "neighbor");
        Assert.Equal("high", neighbor.DefaultEffort);
        Assert.Equal("priority", neighbor.DefaultServiceTier);
    }

    [Fact]
    public void AstraCannotUseUnlistedMediumAndLegacyTierCanStillSupplyAnExplicitDefault()
    {
        var model = Assert.IsType<ModelDescriptor>(ProviderSetup.ReadCodexCatalogModel(Json("""
            {"model":"gpt-6-astra","supportedReasoningEfforts":[{"reasoningEffort":"low"}],"defaultReasoningEffort":"low",
             "serviceTiers":[],"additionalSpeedTiers":["fast"],"defaultServiceTier":"fast"}
            """)));
        Assert.Empty(model.DefaultEffort);
        Assert.Equal(["low"], model.EffortLevels);
        Assert.Equal("fast", model.DefaultServiceTier);
        Assert.True(model.SupportsFastMode);
        Assert.Equal("fast", Assert.Single(model.ServiceTiers!).Id);
    }

    [Fact]
    public void DefaultClaimsAloneNeverSupplyOptions()
    {
        var model = Assert.IsType<ModelDescriptor>(ProviderSetup.ReadCodexCatalogModel(Json("""
            {"model":"same-model","defaultReasoningEffort":"medium","defaultServiceTier":"priority"}
            """)));
        Assert.Empty(model.EffortLevels);
        Assert.Empty(model.DefaultEffort);
        Assert.Empty(model.ServiceTiers!);
        Assert.Null(model.DefaultServiceTier);
        Assert.False(model.SupportsFastMode);
    }

    private static JsonElement Json(string value)
    {
        using var document = JsonDocument.Parse(value);
        return document.RootElement.Clone();
    }
}
