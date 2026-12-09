using System.Text.Json;
using LiberCode.Contracts;
using LiberCode.Providers;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3AcpRuntimeModelMetadataBoundaryTests
{
    [Fact]
    public void SessionModeNamesDoNotBecomeRuntimeModelOrEffortChoices()
    {
        // Frozen runtimeModel.test.ts:25: those are session-mode choices,
        // not permission to infer a different provider/model/effort route.
        using var response = JsonDocument.Parse("""
            {"sessionId":"session-1","modes":{"currentModeId":" code ","availableModes":[
              {"id":" ask ","name":" Ask ","description":" Request approval "},
              {"id":" code ","name":" Code "}
            ]},"configOptions":[]}
            """);
        var fallback = Assert.Single(ProviderSetup.ReadAcpPreviewModels(response.RootElement, supportsPictures: false));
        Assert.Equal("default", fallback.Id);
        Assert.Empty(fallback.EffortLevels);
        var knownEmpty = Assert.IsType<ModelDescriptor>(ProviderSetup.ReadReportedAcpModelOptions(fallback, response.RootElement));
        Assert.Equal(fallback.Id, knownEmpty.Id);
        Assert.Empty(knownEmpty.EffortOptions!);
        Assert.Empty(knownEmpty.ServiceTiers!);
    }

    [Fact]
    public void InitializeModeMetadataWithNullDescriptionsDoesNotCreateUnreportedModels()
    {
        // Frozen runtimeModel.test.ts:72: absent actual model/option evidence
        // stays distinct from a deliberately advertised empty choices array.
        using var response = JsonDocument.Parse("""
            {"protocolVersion":1,"_meta":{"modeState":{"currentModeId":"code","availableModes":[
              {"id":"ask","name":"Ask","description":null},
              {"id":"code","name":"Code","description":"Edit files","_meta":null}
            ],"_meta":null}}}
            """);
        var fallback = Assert.Single(ProviderSetup.ReadAcpPreviewModels(response.RootElement, supportsPictures: false));
        Assert.Equal("default", fallback.Id);
        Assert.False(fallback.SupportsImageInput);
        Assert.Empty(fallback.EffortLevels);
        Assert.Null(ProviderSetup.ReadReportedAcpModelOptions(fallback, response.RootElement));
    }

    [Theory]
    [InlineData("observe", true)]
    [InlineData(" observe ", false)]
    [InlineData("other", false)]
    public void ModelChoicesRequireExactStableIdentityAndUseOnlyExplicitOptions(string activeChoice, bool admitted)
    {
        using var response = JsonDocument.Parse("""
            {"sessionId":"fixture","_meta":{"modeState":{"currentModeId":"ask","availableModes":[{"id":"ask","name":"Ask"}]}},
             "configOptions":[
              {"configId":"models","category":"model","type":"select","currentValue":"observe",
               "options":[{"value":__CHOICE__,"name":"Visible model","description":null}]},
              {"configId":"effort","category":"thinking","type":"select","currentValue":"low",
               "options":[{"group":"group","options":[{"value":"low","name":"Low","description":null}]}]}
            ]}
            """.Replace("__CHOICE__", JsonSerializer.Serialize(activeChoice), StringComparison.Ordinal));
        var candidates = ProviderSetup.ReadAcpPreviewModels(response.RootElement, supportsPictures: true);
        Assert.Equal(admitted ? ["default", "observe"] : new[] { "default" }, candidates.Select(model => model.Id));
        Assert.All(candidates, candidate =>
        {
            Assert.Equal(ProviderDriverKind.AcpRegistry, candidate.Driver);
            Assert.Equal("low", candidate.DefaultEffort);
            Assert.Equal("Low", Assert.Single(candidate.EffortOptions!).Label);
        });
        if (admitted) Assert.Equal("Visible model", candidates[^1].Label);
    }
}
