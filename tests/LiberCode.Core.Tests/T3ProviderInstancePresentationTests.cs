using System.Text.Json;
using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using LiberCode.Providers;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3ProviderInstancePresentationTests
{
    [Theory]
    [InlineData(ProviderHealth.Unverified)]
    [InlineData(ProviderHealth.ModelCatalogUnavailable)]
    public void CatalogLabelsCanBeRetainedOnlyForTheirOwnExactInstance(ProviderHealth health)
    {
        var model = Model("Shared model");
        var snapshot = Instance("fixture-one", "North station", model);
        var unavailable = new ProviderDetection(snapshot with { IsAuthenticated = false, Models = [] }, health);
        var retained = ProviderCatalogAvailability.RetainModelMetadata(snapshot, unavailable);

        Assert.Equal(health, retained.Health);
        Assert.False(retained.Instance.IsAuthenticated);
        Assert.Equal("fixture-one", retained.Instance.InstanceId);
        Assert.Same(model, Assert.Single(retained.Instance.Models));

        var other = unavailable with { Instance = unavailable.Instance with { InstanceId = "fixture-two" } };
        Assert.Same(other, ProviderCatalogAvailability.RetainModelMetadata(snapshot, other));
        var signedOut = unavailable with { Health = ProviderHealth.SignedOut };
        Assert.Empty(ProviderCatalogAvailability.RetainModelMetadata(snapshot, signedOut).Instance.Models);
        var missing = unavailable with { Instance = unavailable.Instance with { IsAvailable = false } };
        Assert.Empty(ProviderCatalogAvailability.RetainModelMetadata(snapshot, missing).Instance.Models);
    }

    [Fact]
    public void SameDriverAndSlugRemainSeparateInReadOnlyLabelSearch()
    {
        var shared = Model("Shared model");
        var north = Instance("fixture-one", "North station", shared);
        var south = Instance("fixture-two", "Zulu station", shared);
        var favorites = new HashSet<ModelFavorite> { new(north.InstanceId, shared.Id) };

        var rows = new[] { south, north }.SelectMany(instance =>
            instance.Models.Select(model => (Instance: instance, Model: model)));
        string[] Search(string term) => ModelPickerSearch.Rank(rows, term, row => new ModelPickerSearch.Fields(
            row.Model.Label, ModelPickerSearch.DriverId(row.Instance.Driver), row.Instance.DisplayName,
            row.Model.Id, Favorite: ModelFavoriteCatalog.IsFavorite(favorites, row.Instance, row.Model)))
            .Select(row => row.Instance.InstanceId).ToArray();

        Assert.Equal(["fixture-one", "fixture-two"], Search("shared model"));
        Assert.Equal(["fixture-one"], Search("north station shared"));
        Assert.Equal(["fixture-two"], Search("zulu station shared"));
        Assert.True(ModelFavoriteCatalog.IsFavorite(favorites, north, shared));
        Assert.False(ModelFavoriteCatalog.IsFavorite(favorites, south, shared));
    }

    [Fact]
    public void KnownOptionsSurviveStoredMetadataRoundTripWithoutStartingAProvider()
    {
        var saved = new ModelSelection("fixture-two", ProviderDriverKind.Claude, "fixture/model", "high", "fixture-tier",
            Thinking: true, Ultracode: false, ContextWindow: "fixture-window");
        var model = Model("Shared model") with
        {
            SupportsThinkingToggle = true,
            SupportsUltracode = true,
            ServiceTiers = [new("fixture-tier", "Fixture tier")],
            ContextWindows = ["fixture-window"],
        };
        var serialized = JsonSerializer.Serialize(saved, LiberCodeJsonContext.Default.ModelSelection);
        var reloaded = Assert.IsType<ModelSelection>(
            JsonSerializer.Deserialize(serialized, LiberCodeJsonContext.Default.ModelSelection));

        Assert.Equal(saved, reloaded);
        Assert.Equal(saved, ComposerModelOptionPolicy.ValidateCatalogSelection(reloaded, model));
        Assert.Null(ComposerModelOptionPolicy.ValidateCatalogSelection(reloaded, model with { Id = "fixture/other" }));
    }

    private static ModelDescriptor Model(string label) =>
        new("fixture/model", label, ProviderDriverKind.Claude, ["low", "high"], "low");

    private static ProviderInstanceInfo Instance(string id, string label, ModelDescriptor model) =>
        new(id, ProviderDriverKind.Claude, label, "", true, true, [model]);
}
