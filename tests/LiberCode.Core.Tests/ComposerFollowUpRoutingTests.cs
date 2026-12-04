using LiberCode.Contracts;
using LiberCode.Core.Orchestration;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class ComposerFollowUpRoutingTests
{
    private static readonly ModelSelection Codex = new("codex-local", ProviderDriverKind.Codex, "model-a", "high");
    private static readonly ComposerRunningTurn Active = new(Codex, RuntimeMode.Auto, InteractionMode.Default);

    [Fact]
    public void AllowsFallbackOnlyInsideMatchingOrdinaryLocalTurn()
    {
        Assert.True(CanRestart(Active));
        Assert.False(CanRestart(null));
        Assert.False(CanRestart(Active, cancelled: true));
        Assert.False(CanRestart(Active, pending: true));
        Assert.False(CanRestart(Active, multiModel: true));
        Assert.False(CanRestart(Active, activeChildren: true));
        Assert.False(CanRestart(Active, plainText: false));
        Assert.False(CanRestart(Active, canSteer: false));
    }

    [Fact]
    public void ChangedModelProviderInstanceEffortOrPermissionsRequireQueue()
    {
        Assert.False(CanRestart(Active, Codex with { ModelId = "model-b" }));
        Assert.False(CanRestart(Active, Codex with { InstanceId = "codex-other" }));
        Assert.False(CanRestart(Active, Codex with { Effort = "low" }));
        Assert.False(CanRestart(Active, runtime: RuntimeMode.ApprovalRequired));
        Assert.False(CanRestart(Active, runtime: RuntimeMode.FullAccess));
        Assert.False(CanRestart(Active, runtime: null));
        Assert.False(CanRestart(Active, interaction: InteractionMode.Plan));
        var other = Codex with { Driver = ProviderDriverKind.Pi };
        Assert.False(CanRestart(Active with { Selection = other }, other));
    }

    private static bool CanRestart(
        ComposerRunningTurn? active, ModelSelection? selection = null,
        RuntimeMode? runtime = RuntimeMode.Auto, InteractionMode? interaction = InteractionMode.Default,
        bool canSteer = true, bool cancelled = false, bool pending = false,
        bool multiModel = false, bool activeChildren = false, bool plainText = true) =>
        ComposerFollowUpRouting.CanRestart(active, selection ?? Codex, runtime, interaction,
            canSteer, cancelled, pending, multiModel, activeChildren, plainText);
}
