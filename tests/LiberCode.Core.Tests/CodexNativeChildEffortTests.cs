using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using LiberCode.Providers;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class CodexNativeChildEffortTests
{
    [Theory]
    [InlineData("activity")]
    [InlineData("spawn")]
    [InlineData("activity-then-spawn")]
    [InlineData("spawn-then-sparse")]
    public void NativeCodexChildrenKeepExplicitEffortAndNeverInheritTheParentEffort(string source)
    {
        var parent = new ModelSelection("fixture", ProviderDriverKind.Codex, "fixture-parent-model", "low");
        using var coordinator = new DelegationCoordinator(new InMemoryOrchestrationEngine(),
            (_, _) => throw new InvalidOperationException("Native event projection never launches a child."));
        const string activity = """
            {"method":"item/started","params":{"threadId":"fixture-native-thread","turnId":"fixture-native-turn","item":{"type":"subAgentActivity","kind":"started","agentThreadId":"fixture-child","agentPath":"/root/fixture","reasoningEffort":"medium"}}}
            """;
        const string spawn = """
            {"method":"item/completed","params":{"threadId":"fixture-native-thread","turnId":"fixture-native-turn","item":{"type":"collabAgentToolCall","tool":"spawnAgent","model":"fixture-model","reasoningEffort":"high","receiverThreadIds":["fixture-child"],"agentsStates":{"fixture-child":{"status":"inProgress"}}}}}
            """;
        const string sparseCompletion = """
            {"method":"item/completed","params":{"threadId":"fixture-native-thread","turnId":"fixture-native-turn","item":{"type":"subAgentActivity","kind":"completed","agentThreadId":"fixture-child","agentPath":"/root/fixture","summary":"Fixture result"}}}
            """;
        var frames = source switch
        {
            "activity" => new[] { activity },
            "spawn" => new[] { spawn },
            "activity-then-spawn" => new[] { activity, spawn },
            _ => new[] { spawn, sparseCompletion }
        };
        // The fallback is the existing desktop projection on the red tree.
        var projector = typeof(ProviderSubagentUpdate).GetMethod("ProjectSelection", [typeof(ModelSelection)]);
        string? stableId = null;
        foreach (var frame in frames)
        {
            var child = Assert.IsType<ProviderSubagentUpdate>(Assert.Single(ProviderOrchestrationEvents.ParseCodex(frame)).Subagent);
            var selection = projector?.Invoke(child, [parent]) as ModelSelection
                ?? parent with { ModelId = child.Model ?? parent.ModelId };
            var state = child.Status == ThreadStatus.Completed ? DelegatedTaskState.Completed : DelegatedTaskState.Running;
            coordinator.ApplyNative("fixture-app-thread", "fixture-app-turn", child.Id, child.Title, selection, state, child.Detail);
            var stored = Assert.Single(coordinator.ListByParent("fixture-app-thread"));
            if (stableId is not null) Assert.Equal(stableId, stored.TaskId);
            stableId = stored.TaskId;
            var expected = frame == activity ? "" : "high";
            Assert.True(stored.Selection.Effort == expected,
                "Native Codex child effort comes only from its own spawn, never the parent.");
        }
        if (source == "spawn-then-sparse")
        {
            var stored = Assert.Single(coordinator.ListByParent("fixture-app-thread"));
            Assert.Equal(DelegatedTaskState.Completed, stored.State);
            Assert.Equal("Fixture result", stored.Summary);
        }
    }
}
