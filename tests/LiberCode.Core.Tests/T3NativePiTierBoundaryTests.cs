using System.Text.Json;
using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using LiberCode.Providers;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3NativePiTierBoundaryTests
{
    // Frozen Pi status.test.ts:353 / adapter.test.ts:1968.
    // Native Pi has no acknowledged service-tier transport yet. Inventory
    // metadata alone must not create a picker option or override reasoning.
    [Theory]
    [InlineData("priority")]
    [InlineData("ultrafast")]
    [InlineData("default")]
    public void UnforwardablePiTiersStayUnselectableWithoutDroppingThinking(string requestedTier)
    {
        using var inventory = JsonDocument.Parse("""
            {"models":[{"provider":"fixture","id":"model","reasoning":true,
              "serviceTiers":[{"id":"priority","name":"Fast"},{"id":"ultrafast","name":"Ultrafast"}]}]}
            """);
        var model = Assert.Single(ProviderSetup.ParsePiModels(inventory.RootElement, default));
        Assert.Null(model.ServiceTiers);
        Assert.Contains("high", model.EffortLevels);
        var requested = new ModelSelection("fixture", ProviderDriverKind.Pi, model.Id, "high", ServiceTier: requestedTier);
        var validated = Assert.IsType<ModelSelection>(ComposerModelOptionPolicy.ValidateCatalogSelection(requested, model));
        Assert.Null(validated.ServiceTier);
        Assert.Equal("high", validated.Effort);
    }
}
