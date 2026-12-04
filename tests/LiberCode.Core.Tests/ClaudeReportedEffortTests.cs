using System.Text.Json;
using LiberCode.Providers;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class ClaudeReportedEffortTests
{
    private static readonly Version CliVersion = new(2, 1, 324);

    [Theory]
    [InlineData("""{"supportsEffort":false,"supportedEffortLevels":["low","high","max","ultrathink"]}""")]
    [InlineData("""{"supportsEffort":true,"supportedEffortLevels":[]}""")]
    [InlineData("""{"supportsEffort":true,"supportedEffortLevels":{"low":true}}""")]
    public void KnownRouteDoesNotRecoverBundledLevelsAgainstExplicitCatalogEvidence(string evidence)
    {
        var model = SelectKnown("claude-sonnet-4-6", evidence);
        Assert.Empty(model.EffortLevels);
        Assert.Equal("", model.DefaultEffort);
        Assert.Empty(model.EffortOptions ?? []);
    }

    [Fact]
    public void NarrowAdvertisedEffortsRemainOrderedAndOnlyThoseLevelsReceiveCapLabels()
    {
        var model = SelectKnown("claude-opus-5-5", """{"supportsEffort":true,"supportedEffortLevels":["high","low","high","unknown"]}""",
            """{"effective":{"maxEffortLevel":"low"}}""");

        Assert.Equal(["low", "high"], model.EffortLevels);
        Assert.Equal("low", model.DefaultEffort); // The bundled default "medium" was not advertised.
        Assert.Equal(["Low", "High (capped to Low)"], model.EffortOptions!.Select(option => option.Label));
        Assert.DoesNotContain("max", model.EffortLevels);
        Assert.DoesNotContain("xhigh", model.EffortLevels);
        Assert.DoesNotContain("ultrathink", model.EffortLevels);
    }

    [Fact]
    public void AdvertisedLabelStillRequiresTheTierThatWouldActuallyBeSent()
    {
        var model = SelectKnown("claude-sonnet-4-6", """{"supportedEffortLevels":["low","max"]}""");
        Assert.Equal("high", ProviderSetup.ClaudeWireEffort("max", model.Id));
        Assert.Equal(["low"], model.EffortLevels);
        Assert.Equal("low", model.DefaultEffort);

        model = SelectKnown("claude-sonnet-4-6", """{"supportedEffortLevels":["low","high","max"]}""");
        Assert.Equal(["low", "high", "max"], model.EffortLevels);
        Assert.Equal("high", model.DefaultEffort);
    }

    [Fact]
    public void AQuietLegacyCatalogStillUsesItsExistingBundledChoices()
    {
        var model = SelectKnown("claude-sonnet-4-6", "{}");
        Assert.Equal(["low", "medium", "high", "max", "ultrathink"], model.EffortLevels);
        Assert.Equal("high", model.DefaultEffort);
    }

    private static LiberCode.Contracts.ModelDescriptor SelectKnown(string id, string evidence, string settings = "{}")
    {
        var extraFields = evidence[1..^1];
        var fields = extraFields.Length == 0 ? "" : "," + extraFields;
        using var initialization = JsonDocument.Parse($$"""
            {"models":[{"value":"{{id}}"{{fields}}}]}
            """);
        using var metadata = JsonDocument.Parse(settings);
        return Assert.Single(ProviderSetup.CreateClaudeCatalog(initialization.RootElement, CliVersion, metadata.RootElement),
            item => item.Id == id);
    }
}
