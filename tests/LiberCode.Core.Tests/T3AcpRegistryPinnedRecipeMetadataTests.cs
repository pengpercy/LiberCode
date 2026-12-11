using System.Text.Json;
using LiberCode.Providers;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3AcpRegistryPinnedRecipeMetadataTests
{
    [Fact]
    public void CatalogHidesUnnamedRowsWithoutShadowingALaterValidRecord()
    {
        using var index = JsonDocument.Parse("""
            {"agents":[
              {"id":"empty","name":"","version":"1.2.3","distribution":{"npx":{"package":"@fixture/empty@1.2.3"}}},
              {"id":"compat","name":" \t\u00a0 ","version":"1.2.3","distribution":{"npx":{"package":"@fixture/old@1.2.3"}}},
              {"id":"missing","version":"1.2.3","distribution":{"npx":{"package":"@fixture/missing@1.2.3"}}},
              {"id":"number","name":123,"version":"1.2.3","distribution":{"npx":{"package":"@fixture/number@1.2.3"}}},
              {"id":"compat","name":"  Example Agent  ","version":"1.2.4","distribution":{"npx":{"package":"@fixture/agent@1.2.4"}}}
            ]}
            """);

        var entries = ProviderSetup.ParseRegistry(index.RootElement, "linux-x86_64");
        Assert.True(entries.Count == 1, "The ACP registry must not expose rows with missing or blank display names.");
        var visible = Assert.Single(entries);
        Assert.Equal("compat", visible.Id);
        Assert.Equal("Example Agent", visible.Name);
        Assert.Equal("1.2.4", visible.Version);
        Assert.Equal("@fixture/agent@1.2.4", Assert.Single(visible.Distributions).Package);
    }

    [Fact]
    public void CatalogRejectsAnUnpinnedRecipeAndInvalidVersionLabels()
    {
        using var index = JsonDocument.Parse("""
            {"agents":[
              {"id":"valid","name":"Valid","version":"1.2.3","distribution":{"npx":{"package":"@fixture/agent@1.2.3"}}},
              {"id":"floating","name":"Floating","version":"1.2.3","distribution":{"npx":{"package":"@fixture/agent@latest"}}},
              {"id":"blank","name":"Blank version","version":"\t","distribution":{"npx":{"package":"@fixture/agent@1.2.3"}}},
              {"id":"parent","name":"Parent","version":"..","distribution":{"npx":{"package":"@fixture/agent@1.2.3"}}}
            ]}
            """);

        var retained = Assert.Single(ProviderSetup.ParseRegistry(index.RootElement, "linux-x86_64"));
        Assert.Equal("valid", retained.Id);
        Assert.Equal("@fixture/agent@1.2.3", Assert.Single(retained.Distributions).Package);
    }
}
