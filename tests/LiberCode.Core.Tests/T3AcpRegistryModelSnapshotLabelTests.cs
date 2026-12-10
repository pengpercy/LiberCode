using System.Text.Json;
using LiberCode.Contracts;
using LiberCode.Providers;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3AcpRegistryModelSnapshotLabelTests
{
    [Fact]
    public void FreshGroupedSnapshotReplacesAnOlderFlatCatalogWithoutBorrowingLabels()
    {
        using var earlier = JsonDocument.Parse("""
            {"models":{"currentModelId":"default","availableModels":[
              {"modelId":"local/first","name":"First model"},{"modelId":"default","name":"Earlier default"}]}}
            """);
        using var later = JsonDocument.Parse("""
            {"configOptions":[{"id":"replacement-model","type":"select","category":"model","currentValue":"default",
              "options":[{"group":"choices","name":"Models","options":[{"value":"default","name":"New default"}]}]}]}
            """);

        var before = ProviderSetup.ReadAcpDiscoveredCatalog(ProviderDriverKind.AcpRegistry, earlier.RootElement);
        var after = ProviderSetup.ReadAcpDiscoveredCatalog(ProviderDriverKind.AcpRegistry, later.RootElement);

        Assert.Equal(new[] { "local/first", "default" }, before.Select(model => model.Id));
        var current = Assert.Single(after);
        Assert.Equal("default", current.Id);
        Assert.Equal("New default", current.Label);
        Assert.Equal("Earlier default", before[1].Label);
    }
}
