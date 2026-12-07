using System.Text.Json;
using LiberCode.Contracts;
using LiberCode.Core.Mcp;
using LiberCode.Core.Orchestration;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class RetainedOrchestratorPipeTests
{
    [Fact]
    public async Task MatchingRpcConsumesOneAnnouncementAndNeverBorrowsTheNextRunsAuthority()
    {
        var engine = new InMemoryOrchestrationEngine();
        var selection = new ModelSelection("provider", ProviderDriverKind.Codex, "model", "");
        var thread = engine.CreateThread("project", "Project", "Conversation", selection);
        using var coordinator = new DelegationCoordinator(engine, (_, _) => Task.FromResult(new DelegationResult(DelegatedTaskState.Completed, null)));
        using var firstLifetime = new CancellationTokenSource();
        using var secondLifetime = new CancellationTokenSource();
        int toolCalls = 0;
        OrchestratorMcpServer Run(string id) => new(engine, coordinator, () =>
        {
            Interlocked.Increment(ref toolCalls);
            return [];
        }, new(thread, id, Path.GetTempPath()));
        var first = Run("one");
        using var bridge = new RetainedOrchestratorPipe(first, listen: false);
        const string rpc = """
            {"jsonrpc":"2.0","id":1,"method":"tools/call","params":{"name":"orchestrator_capabilities","arguments":{}}}
            """;
        Assert.Contains("No authorized", await bridge.HandleAsync(rpc, default));
        Assert.True(bridge.Begin(first, firstLifetime.Token));
        using var empty = JsonDocument.Parse("{}");
        var requestBeforeNotification = bridge.HandleAsync(rpc, default);
        Assert.False(requestBeforeNotification.IsCompleted);
        bridge.Announce("item-one", "orchestrator_capabilities", empty.RootElement);
        Assert.Contains("providers", await requestBeforeNotification);
        bridge.Complete("item-one");
        bridge.Announce("item-one", "orchestrator_capabilities", empty.RootElement); // duplicate terminal item
        bridge.End();
        Assert.True(bridge.CanReuse);
        Assert.Contains("No authorized", await bridge.HandleAsync(rpc, default));
        Assert.True(bridge.Begin(Run("two"), secondLifetime.Token));
        bridge.Announce("item-two", "orchestrator_capabilities", empty.RootElement);
        Assert.Contains("providers", await bridge.HandleAsync(rpc, default));
        var duplicate = bridge.HandleAsync(rpc, default);
        Assert.False(duplicate.IsCompleted);
        bridge.End();
        Assert.Contains("No authorized", await duplicate);
        Assert.False(bridge.CanReuse); // outstanding callback prevents another handoff
        Assert.False(bridge.Begin(Run("three"), default));
        Assert.Equal(2, toolCalls);
    }
}
