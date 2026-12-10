using System.Text.Json;
using LiberCode.Providers;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3AcpRegistryPinnedRecipeMetadataTests
{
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
