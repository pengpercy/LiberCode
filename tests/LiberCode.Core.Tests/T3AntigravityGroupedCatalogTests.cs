using System.Text.Json;
using LiberCode.Contracts;
using LiberCode.Providers;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3AntigravityGroupedCatalogTests
{
    [Fact]
    public void FlattensNativeGroupsAndKeepsDistinctIdsAndOnlyReportedEffort()
    {
        using var session = JsonDocument.Parse("""
            {"configOptions":[
              {"id":"model","category":"model","type":"select","currentValue":"gemini-pro-agent","options":[
                {"groupId":"Flash","name":"Flash","options":[
                  {"value":"gemini-3.7-flash-high","name":"Flash high"},
                  {"value":"gemini-3.7-flash-medium","name":"Flash medium"}]},
                {"groupId":"Pro","name":"Pro","options":[
                  {"value":"gemini-pro-agent","name":"Gemini Pro"},
                  {"value":"gemini-3.7-flash-high","name":"Duplicate label"}]}]},
              {"id":"thinking_level","category":"thought_level","type":"select","currentValue":"high","options":[
                {"value":"low","name":"Low"},{"value":"high","name":"High"}]}]}
            """);
        var models = ProviderSetup.ReadAcpDiscoveredCatalog(ProviderDriverKind.Antigravity, session.RootElement);

        Assert.Equal(new[] { "gemini-3.7-flash-high", "gemini-3.7-flash-medium", "gemini-pro-agent" },
            models.Select(model => model.Id));
        Assert.Equal("Flash high", models[0].Label);
        Assert.Empty(models[0].EffortLevels);
        Assert.Empty(models[1].EffortLevels);
        Assert.Equal(new[] { "low", "high" }, models[2].EffortLevels);
        Assert.Equal("high", models[2].DefaultEffort);
    }
}
