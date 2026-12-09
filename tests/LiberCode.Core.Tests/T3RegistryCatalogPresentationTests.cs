using LiberCode.Contracts;
using LiberCode.Providers;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3RegistryCatalogPresentationTests
{
    [Theory] // Frozen ProviderRegistry.test.ts:1080, :1205, :1605, :2762.
    [InlineData(ProviderDriverKind.Cursor)]
    [InlineData(ProviderDriverKind.Claude)]
    [InlineData(ProviderDriverKind.Codex)]
    [InlineData(ProviderDriverKind.OpenCode)]
    public void FinishedListingRemovalsCannotComeBackThroughMetadataRetention(ProviderDriverKind driver)
    {
        var current = new ModelDescriptor("current-model", "Current", driver, [], "");
        var removed = new ModelDescriptor("retired-model", "Retired", driver, [], "");
        var previous = new ProviderInstanceInfo("fixture", driver, "Fixture", "", true, true, [current, removed]);
        var completed = new ProviderDetection(previous with { Models = [current] }, ProviderHealth.Ready);
        var first = ProviderCatalogAvailability.RetainModelMetadata(previous, completed);
        Assert.Same(completed, first);
        Assert.Same(current, Assert.Single(first.Instance.Models));

        var incomplete = new ProviderDetection(first.Instance with
        {
            IsAuthenticated = false,
            Models = []
        }, ProviderHealth.ModelCatalogUnavailable);
        var fallback = ProviderCatalogAvailability.RetainModelMetadata(first.Instance, incomplete);
        Assert.Same(current, Assert.Single(fallback.Instance.Models));
        Assert.Equal(ProviderHealth.ModelCatalogUnavailable, fallback.Health);
    }

    [Theory] // Frozen ProviderRegistry.test.ts:967, :1026, :1120, :1248.
    [InlineData(ProviderHealth.Unverified)]
    [InlineData(ProviderHealth.ModelCatalogUnavailable)]
    public void IncompleteMetadataPreservesOrderButNeverCrossesInstanceOrProvider(ProviderHealth health)
    {
        var previous = new ProviderInstanceInfo("fixture", ProviderDriverKind.AcpRegistry, "Fixture", "",
            true, true,
            [
                new("default", "Default", ProviderDriverKind.AcpRegistry, [], ""),
                new("second", "Second", ProviderDriverKind.AcpRegistry, [], "")
            ]);
        var incomplete = new ProviderDetection(previous with { IsAuthenticated = false, Models = [] }, health);
        var labels = ProviderCatalogAvailability.RetainModelMetadata(previous, incomplete);
        Assert.Equal(["default", "second"], labels.Instance.Models.Select(model => model.Id));
        Assert.Same(previous.Models, labels.Instance.Models);
        Assert.Equal(health, labels.Health);
        Assert.Same(incomplete, ProviderCatalogAvailability.RetainModelMetadata(
            previous with { InstanceId = "different" }, incomplete));
        Assert.Same(incomplete, ProviderCatalogAvailability.RetainModelMetadata(
            previous with { Driver = ProviderDriverKind.OpenCode }, incomplete));
    }
}
