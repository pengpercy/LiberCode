using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class T3NativeChildMetadataProjectionTests
{
    [Fact]
    public void SameNativeChildAttemptKeepsIdentityWhenMetadataAndModelArrive()
    {
        var engine = new InMemoryOrchestrationEngine();
        using var coordinator = new DelegationCoordinator(engine,
            (_, _) => throw new InvalidOperationException("This fixture never starts a delegated task."));
        var initial = new ModelSelection("fixture", ProviderDriverKind.Codex, "provisional-model", "");

        coordinator.ApplyNative("fixture-parent", "fixture-turn", "native-child", "Provisional title", initial,
            DelegatedTaskState.Running, "Local inert progress");
        var first = Assert.Single(coordinator.ListByParent("fixture-parent"));

        coordinator.ApplyNative("fixture-parent", "fixture-turn", "native-child", "Reported title",
            initial with { ModelId = "reported-model" }, DelegatedTaskState.Running, null);
        var second = Assert.Single(coordinator.ListByParent("fixture-parent"));

        Assert.Equal(first.TaskId, second.TaskId);
        Assert.Equal(first.CreatedAt, second.CreatedAt);
        Assert.Equal(first.StartedAt, second.StartedAt);
        Assert.Equal("Reported title", second.Title);
        Assert.Equal("reported-model", second.Selection.ModelId);
        Assert.Equal("Local inert progress", second.Summary);
        Assert.Null(second.ChildThreadId);
    }
}
