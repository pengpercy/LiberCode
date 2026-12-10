using System.Text.Json;
using LiberCode.Providers;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3OpenCodeV2CatalogProjectionTests
{
    [Fact] // T3 openCode2Catalog.test.ts:67, projection only.
    public void SameSlugUnderDifferentProvidersRetainsEachDisplayLabel()
    {
        using var models = JsonDocument.Parse("""
            {"location":{"directory":"/fixture"},"data":[
              {"id":"example","providerID":"go","name":"Example","status":"deprecated","settings":{"ignored":"private-fixture"}},
              {"id":"example","providerID":"zen","name":"Example","status":"active"},
              {"id":"example","providerID":"go","name":"Duplicate"}]}
            """);
        using var providers = JsonDocument.Parse("""
            {"data":[{"id":"go","name":"Go"},{"id":"zen","name":"Zen","settings":{"ignored":"private-fixture"}}]}
            """);

        Assert.Collection(ProviderSetup.ProjectOpenCodeV2CatalogLabels(models.RootElement, providers.RootElement),
            row => Assert.Equal(new ProviderSetup.OpenCodeV2CatalogLabel("go", "example", "Example", "Go", true), row),
            row => Assert.Equal(new ProviderSetup.OpenCodeV2CatalogLabel("zen", "example", "Example", "Zen", false), row));
    }

    [Fact]
    public void ProviderLabelsAreOptionalAndMalformedRowsCannotBecomeCatalogLabels()
    {
        using var models = JsonDocument.Parse("""
            {"data":[{},null,{"providerID":" ","id":"example","name":"Missing provider"},
              {"providerID":"fixture","id":7,"name":"Wrong type"},
              {"providerID":"fixture","id":"valid","name":" Example "}]}
            """);
        using var notCatalog = JsonDocument.Parse("""{"data":{}}""");

        var row = Assert.Single(ProviderSetup.ProjectOpenCodeV2CatalogLabels(models.RootElement, notCatalog.RootElement));
        Assert.Equal(new ProviderSetup.OpenCodeV2CatalogLabel("fixture", "valid", "Example", null, false), row);
        Assert.Empty(ProviderSetup.ProjectOpenCodeV2CatalogLabels(notCatalog.RootElement, default));
    }
}
