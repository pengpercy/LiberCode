using System.Text.Json;
using LiberCode.Providers;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3CodexStandardTierProjectionTests
{
    [Fact]
    public void MissingDefaultDoesNotImplicitlyChooseAnAdvertisedPaidTier()
    {
        using var doc = JsonDocument.Parse("""
            {"model":"fixture-model","displayName":"Fixture","defaultServiceTier":null,
             "additionalSpeedTiers":["fast"],
             "serviceTiers":[{"id":"priority","name":"Fast","description":"Fixture priority description"},
                             {"id":"ultrafast","name":"Ultrafast"}]}
            """);

        var model = ProviderSetup.ReadCodexCatalogModel(doc.RootElement);
        Assert.NotNull(model);
        Assert.Null(model.DefaultServiceTier);
        Assert.True(model.SupportsFastMode);
        Assert.Collection(model.ServiceTiers!,
            priority =>
            {
                Assert.Equal("priority", priority.Id);
                Assert.Equal("Fast", priority.Label);
                Assert.Equal("Fixture priority description", priority.Description);
            },
            ultrafast => Assert.Equal("ultrafast", ultrafast.Id));
    }
}
