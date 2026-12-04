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

    [Fact]
    public async Task SignedOutResponseIsNotInterpretedAsAnEmptyCatalog()
    {
        var detection = await ProviderSetup.ReadCodexCatalogAsync(
            Json("""{"account":null,"requiresOpenaiAuth":true}"""),
            (_, _) => throw new InvalidOperationException("Catalog must not be requested."), CancellationToken.None);
        Assert.Equal(ProviderHealth.SignedOut, detection.Health);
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

    private static JsonElement Json(string value)
    {
        using var document = JsonDocument.Parse(value);
        return document.RootElement.Clone();
    }
}
