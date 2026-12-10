using System.Reflection;
using System.Text.Json;
using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using LiberCode.Providers;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3NativePiDefaultEffortMetadataTests
{
    // Partial counterparts to Pi adapter.test.ts:1918 / :2080. Verify native
    // catalog and selection metadata only, not any live RPC or stored defaults.
    [Fact]
    public void DefaultAliasDoesNotBorrowObservedOrPreviousExplicitThinking()
    {
        using var models = JsonDocument.Parse("""
            {"models":[{"provider":"fixture","id":"model-a","reasoning":true},
                       {"provider":"fixture","id":"model-b","reasoning":true}]}
            """);
        using var state = JsonDocument.Parse("""
            {"model":{"provider":"fixture","id":"model-a"},"thinkingLevel":"medium"}
            """);
        var inventory = ProviderSetup.ParsePiModels(models.RootElement, state.RootElement);
        Assert.Equal("medium", inventory.Single(model => model.Id == "fixture/model-a").DefaultEffort);
        Assert.Empty(inventory.Single(model => model.Id == "fixture/model-b").DefaultEffort);

        foreach (var model in inventory)
        {
            var explicitPick = new ModelSelection("fixture", ProviderDriverKind.Pi, model.Id, "high");
            Assert.Equal("high", ComposerModelOptionPolicy.ValidateCatalogSelection(explicitPick, model)!.Effort);
        }

        var defaultModel = Assert.IsType<ModelDescriptor>(typeof(ProviderSetup)
            .GetField("PiDefaultModel", BindingFlags.Static | BindingFlags.NonPublic)!.GetValue(null));
        Assert.Empty(defaultModel.EffortLevels);
        var aliasWithStaleEffort = new ModelSelection("fixture", ProviderDriverKind.Pi, defaultModel.Id, "high");
        Assert.Empty(ComposerModelOptionPolicy.ValidateCatalogSelection(aliasWithStaleEffort, defaultModel)!.Effort);
    }
}
