using System.Text.Json;
using LiberCode.Contracts;
using LiberCode.Core.Mcp;
using LiberCode.Core.Orchestration;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class OrchestratorCatalogSearchTests
{
    [Fact]
    public async Task CapabilitiesSearchMatchesCanonicalAndUnaccentedModelNames()
    {
        var engine = new InMemoryOrchestrationEngine();
        var selection = new ModelSelection("local-codex", ProviderDriverKind.Codex, "gpt-7", "");
        var thread = engine.CreateThread("fixture", "Fixture", "Read catalog", selection);
        var unexpectedRuns = 0;
        using var coordinator = new DelegationCoordinator(engine, (_, _) =>
        {
            Interlocked.Increment(ref unexpectedRuns);
            return Task.FromResult(new DelegationResult(DelegatedTaskState.Completed, null));
        });
        const string displayLabel = "Cafe\u0301";
        var model = new ModelDescriptor("gpt-7", displayLabel, ProviderDriverKind.Codex, ["low", "high"], "low");
        var decoy = model with { Id = "gpt-5", Label = "Plain local model" };
        var catalog = new ProviderInstanceInfo[]
        {
            new("local-codex", ProviderDriverKind.Codex, "Local Codex", "", true, true, [model, decoy]),
            new("other", ProviderDriverKind.OpenCode, "Other", "", true, true,
                [decoy with { Id = "different", Driver = ProviderDriverKind.OpenCode }])
        };
        var server = new OrchestratorMcpServer(engine, coordinator, () => catalog, new(thread, "fixture", Path.GetTempPath()));

        foreach (var query in new[] { "cafe", "caf\u00e9", "CAFE\u0301", "codex cafe" })
        {
            using var result = await ReadAsync(query);
            var providers = result.RootElement.GetProperty("providers").EnumerateArray().ToArray();
            Assert.Equal(2, providers.Length);
            var provider = providers[0];
            Assert.Equal("local-codex", provider.GetProperty("instanceId").GetString());
            var matches = provider.GetProperty("models");
            Assert.True(matches.GetArrayLength() == 1, "The native capabilities response is scoped by its optional accent-aware model search.");
            Assert.Empty(providers[1].GetProperty("models").EnumerateArray());
            var item = Assert.Single(matches.EnumerateArray());
            Assert.Equal("gpt-7", item.GetProperty("id").GetString());
            Assert.Equal(displayLabel, item.GetProperty("label").GetString());
            Assert.Equal("low", item.GetProperty("defaultEffort").GetString());
        }
        using var noFilter = await ReadAsync("   ");
        Assert.Equal(2, noFilter.RootElement.GetProperty("providers").GetArrayLength());
        using var absent = await ReadAsync("no such fixture name");
        Assert.All(absent.RootElement.GetProperty("providers").EnumerateArray(), provider =>
            Assert.Empty(provider.GetProperty("models").EnumerateArray()));
        Assert.Equal(0, unexpectedRuns);

        async Task<JsonDocument> ReadAsync(string query)
        {
            var call = JsonSerializer.Serialize(new
            {
                jsonrpc = "2.0", id = 1, method = "tools/call",
                @params = new { name = "orchestrator_capabilities", arguments = new { search = query } }
            });
            var response = await server.HandleJsonRpcLineAsync(call);
            using var wrapper = JsonDocument.Parse(response!);
            return JsonDocument.Parse(wrapper.RootElement.GetProperty("result").GetProperty("content")[0]
                .GetProperty("text").GetString()!);
        }
    }
}
