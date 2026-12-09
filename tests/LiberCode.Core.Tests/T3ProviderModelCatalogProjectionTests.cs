using LiberCode.Contracts;
using LiberCode.Providers;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3ProviderModelCatalogProjectionTests
{
    [Fact]
    public void ExplicitManifestClassificationUpdatesKnownRowsWithoutInventingInventory()
    {
        var unknown = Native("synthetic-unknown");
        var nowCurrent = Native("synthetic-current", legacy: true);
        var nowLegacy = Native("synthetic-legacy");
        var source = new[] { unknown, nowCurrent, nowLegacy };
        var catalog = new[]
        {
            Entry(nowCurrent.Id, legacy: false),
            Entry(nowLegacy.Id, legacy: true),
            Entry("synthetic-unreported", legacy: true),
        };
        var result = ProviderSetup.ApplyProviderModelManifest(Instance(source), null, source, catalog);
        Assert.Collection(result,
            row => Assert.Same(unknown, row),
            row => Assert.Equal(nowCurrent with { IsLegacy = false }, row),
            row => Assert.Equal(nowLegacy with { IsLegacy = true }, row));
    }

    [Fact]
    public void QualifiedInventoryIdKeepsItsIdentityWhenKnownFamilyGetsCatalogMetadata()
    {
        var model = Native("openai.gpt-synthetic") with { Aliases = ["fixture-alias"], SupportsThinkingToggle = true };
        var other = Native("vendor.gpt-synthetic");
        var source = new[] { model, other };
        var result = ProviderSetup.ApplyProviderModelManifest(Instance(source), null, source,
            [Entry("gpt-synthetic", legacy: true) with { Label = "Catalog label" }]);
        Assert.Collection(result,
            row => Assert.Equal(model with { Label = "Catalog label", IsLegacy = true }, row),
            row => Assert.Same(other, row));
    }

    private static ModelDescriptor Native(string id, bool legacy = false) =>
        new(id, id, ProviderDriverKind.Codex, ["default"], "default", IsLegacy: legacy);
    private static ProviderManifestModel Entry(string id, bool legacy) => new(id, id, legacy, null, null, null, []);
    private static ProviderInstanceInfo Instance(IReadOnlyList<ModelDescriptor> models) =>
        new("fixture", ProviderDriverKind.Codex, "Fixture", "", true, true, models);
}
