using System.Text.Json;
using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using LiberCode.Providers;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class ComposerModelOptionPolicyTests
{
    [Theory]
    [InlineData("""{}""", true)]
    [InlineData("""{"configOptions":null}""", true)]
    [InlineData("""{"configOptions":{}}""", true)]
    [InlineData("""{"configOptions":[]}""", false)]
    public void MissingOrMalformedEvidenceIsUnknownWhileAnExplicitEmptyListIsKnown(string json, bool unknown)
    {
        var model = new ModelDescriptor("same", "Same", ProviderDriverKind.AcpRegistry, ["high"], "high");
        using var document = JsonDocument.Parse(json);
        var reported = ProviderSetup.ReadReportedAcpModelOptions(model, document.RootElement);
        Assert.Equal(unknown, ComposerModelOptionPolicy.OptionsUnknown(model.Driver, reported is not null));
        if (unknown) Assert.Null(reported);
        else
        {
            Assert.Empty(reported!.EffortLevels);
            Assert.Empty(reported.ServiceTiers!);
        }
    }

    [Fact]
    public void UnadvertisedCurrentValuesDoNotBecomeDispatchDefaults()
    {
        var model = new ModelDescriptor("same", "Same", ProviderDriverKind.AcpRegistry, [], "");
        using var document = JsonDocument.Parse("""
            {"configOptions":[
              {"id":"effort","category":"thought_level","currentValue":"unknown","options":[{"value":"low"}]},
              {"id":"speed","category":"speed","currentValue":"unknown","options":[{"value":"normal"}]}
            ]}
            """);
        var reported = ProviderSetup.ReadReportedAcpModelOptions(model, document.RootElement)!;
        Assert.Equal("low", Assert.Single(reported.EffortLevels));
        Assert.Equal("normal", Assert.Single(reported.ServiceTiers!).Id);
        Assert.Equal("", reported.DefaultEffort);
        Assert.Null(reported.DefaultServiceTier);
    }

    [Fact]
    public void UnverifiedOptionsAreNeverDispatchedButTheSameModelKeepsItsSavedOptions()
    {
        var saved = new ModelSelection("work", ProviderDriverKind.Antigravity, "shared", "high", "priority");
        var tentative = saved with { Effort = "medium", ServiceTier = "other" };
        var dispatch = ComposerModelOptionPolicy.ForDispatch(tentative, optionsUnknown: true);
        Assert.Equal("", dispatch.Effort);
        Assert.Null(dispatch.ServiceTier);
        Assert.Equal(saved, ComposerModelOptionPolicy.ForPersistence(dispatch, saved, optionsUnknown: true));

        var anotherInstance = dispatch with { InstanceId = "personal" };
        var anotherModel = dispatch with { ModelId = "new" };
        Assert.Equal(anotherInstance, ComposerModelOptionPolicy.ForPersistence(anotherInstance, saved, optionsUnknown: true));
        Assert.Equal(anotherModel, ComposerModelOptionPolicy.ForPersistence(anotherModel, saved, optionsUnknown: true));

        Assert.Equal(tentative, ComposerModelOptionPolicy.ForDispatch(tentative, optionsUnknown: false));
        Assert.Equal(dispatch, ComposerModelOptionPolicy.ForPersistence(dispatch, saved, optionsUnknown: false));
        Assert.False(ComposerModelOptionPolicy.OptionsUnknown(ProviderDriverKind.Claude, hasLiveOptions: false));
    }
}
